using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hyperbee.Migrations.Tests;

// A StartMethod or StopMethod name that the runner cannot call used to make it loop without end:
// with a bad start method the migration never ran, and with a bad stop method it ran on every pass.

[TestClass]
[DoNotParallelize] // the fixtures record what ran in a static list
public class LifecycleMethodTests
{
    private const string Profile = "lifecycle-test";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds( 10 );

    [TestInitialize]
    public void Setup() => LifecycleFixture.Ran.Clear();

    [TestMethod]
    public async Task Short_profile_form_throws_and_shows_the_profile_syntax()
    {
        var ex = await AssertLoadFailure( [ShortProfileFormType()] );

        Assert.Contains( "Short_Profile_Form_Migration", ex.Message );
        Assert.Contains( "`development`", ex.Message );
        Assert.Contains( "[Migration( 200, null, null, true, \"development\" )]", ex.Message );
    }

    [TestMethod]
    [DataRow( typeof( Missing_Start_Migration ), "`Missing`" )]
    [DataRow( typeof( Missing_Stop_Migration ), "`Missing`" )]
    [DataRow( typeof( Wrong_Return_Migration ), "`NotABool`" )]
    [DataRow( typeof( With_Parameters_Migration ), "`WithToken`" )]
    [DataRow( typeof( Private_Method_Migration ), "`Hidden`" )]
    public async Task Method_the_runner_cannot_call_throws( Type migration, string method )
    {
        var ex = await AssertLoadFailure( [migration] );

        Assert.Contains( method, ex.Message );
    }

    [TestMethod]
    public async Task Bad_name_stops_the_run_before_an_earlier_migration_runs()
    {
        await AssertLoadFailure( [typeof( Valid_Migration ), typeof( Missing_Stop_Migration )] );
    }

    [TestMethod]
    public async Task Bad_name_throws_with_down_direction()
    {
        await AssertLoadFailure( [typeof( Missing_Stop_Migration )], new Store( "record.212.missing-stop-migration" ), Direction.Down );
    }

    [TestMethod]
    public async Task Bad_name_on_an_applied_migration_is_ignored()
    {
        await Run( [typeof( Valid_Migration ), typeof( Missing_Stop_Migration )], new Store( "record.212.missing-stop-migration" ) );

        AssertRan( nameof( Valid_Migration ) );
    }

    [TestMethod]
    public async Task Bad_name_after_the_target_version_is_ignored()
    {
        await Run( [typeof( Valid_Migration ), typeof( Missing_Stop_Migration )], new Store(), toVersion: 210 );

        AssertRan( nameof( Valid_Migration ) );
    }

    [TestMethod]
    [DataRow( typeof( Cron_With_Unused_Name_Migration ) )]
    [DataRow( typeof( Interface_With_Unused_Name_Migration ) )]
    public async Task Bad_name_the_runner_never_uses_is_ignored( Type migration )
    {
        await Run( [migration], new Store() );

        AssertRan( migration.Name );
    }

    [TestMethod]
    public async Task Bad_name_after_a_cron_target_that_is_not_due_throws()
    {
        // the run goes on past a target that it skips, so the check before the run misses 221
        var store = new Store( "record.216.cron-with-unused-name-migration" ) { RunOn = DateTimeOffset.UtcNow.AddHours( 1 ) };

        await Assert.ThrowsExactlyAsync<MigrationLoadException>( () =>
            Run( [typeof( Cron_With_Unused_Name_Migration ), typeof( Missing_Start_After_Cron_Migration )], store, toVersion: 216 ) );

        AssertRan();
    }

    [TestMethod]
    public async Task Overloaded_method_uses_the_one_without_parameters()
    {
        await Run( [typeof( Overloaded_Start_Migration )], new Store() );

        AssertRan( nameof( Overloaded_Start_Migration ) );
    }

    [TestMethod]
    [DataRow( typeof( Start_Never_Ready_Migration ), "record.219.start-never-ready-migration" )]
    [DataRow( typeof( Stop_Never_Done_Migration ), "record.220.stop-never-done-migration" )]
    public async Task Cancellation_ends_a_migration_that_keeps_waiting( Type migration, string recordId )
    {
        using var cancellation = new CancellationTokenSource( TimeSpan.FromMilliseconds( 200 ) );
        var store = new Store();

        // RunAsync logs a cancellation and returns
        await Run( [migration], store, cancellationToken: cancellation.Token );

        Assert.IsTrue( cancellation.IsCancellationRequested );
        CollectionAssert.AreEqual( new[] { InProgressRecord.IdFor( recordId ) }, store.Ids.ToArray() ); // interrupted, not applied
    }

    // helpers

    private static void AssertRan( params string[] names ) => CollectionAssert.AreEqual( names, LifecycleFixture.Ran );

    private static async Task<MigrationLoadException> AssertLoadFailure( Type[] migrations, Store store = null, Direction direction = Direction.Up )
    {
        store ??= new Store();
        var before = store.Ids.ToArray();

        var ex = await Assert.ThrowsExactlyAsync<MigrationLoadException>( () => Run( migrations, store, direction ) );

        AssertRan(); // nothing ran
        CollectionAssert.AreEquivalent( before, store.Ids.ToArray() ); // and the ledger is unchanged

        return ex;
    }

    private static async Task Run( Type[] migrations, Store store, Direction direction = Direction.Up, long toVersion = 0, CancellationToken cancellationToken = default )
    {
        var options = new MigrationOptions( new TestActivator() ) { Direction = direction, ToVersion = toVersion };
        options.Assemblies.Add( new TypeListAssembly( migrations ) );
        options.Profiles.Add( Profile );

        // The broken runner never returned. Stop it when a test gives up, so it doesn't keep a thread busy.
        var logger = new StoppableLogger();
        var run = Task.Run( () => new MigrationRunner( store, options, logger ).RunAsync( cancellationToken ), CancellationToken.None );

        try
        {
            await run.WaitAsync( Timeout, CancellationToken.None );
        }
        finally
        {
            logger.Stop = true;
        }
    }

    // The compiler decides which constructor `[Migration( 200, "development" )]` calls, so take the attribute
    // from a class that uses it. That class is abstract: a concrete one would have no profile, and every
    // other suite that scans this assembly would run it.
    private static Type ShortProfileFormType()
    {
        var data = typeof( Short_Profile_Form ).GetCustomAttributesData().Single( x => x.AttributeType == typeof( MigrationAttribute ) );
        var attribute = new CustomAttributeBuilder( data.Constructor, data.ConstructorArguments.Select( x => x.Value ).ToArray() );

        var type = AssemblyBuilder.DefineDynamicAssembly( new AssemblyName( "ShortProfileForm" ), AssemblyBuilderAccess.Run )
            .DefineDynamicModule( "Main" )
            .DefineType( "Short_Profile_Form_Migration", TypeAttributes.Public, typeof( Short_Profile_Form ) );

        type.SetCustomAttribute( attribute );

        return type.CreateType();
    }

    private sealed class TypeListAssembly( Type[] types ) : Assembly
    {
        public override Type[] GetTypes() => types;
    }

    private sealed class TestActivator : IMigrationActivator
    {
        public Migration CreateInstance( Type migrationType ) => (Migration) Activator.CreateInstance( migrationType );
    }

    private sealed class StoppableLogger : ILogger<MigrationRunner>
    {
        public volatile bool Stop;

        public IDisposable BeginScope<TState>( TState state ) => NullLogger.Instance.BeginScope( state );
        public bool IsEnabled( LogLevel logLevel ) => true;

        public void Log<TState>( LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter )
        {
            if ( Stop )
                throw new InvalidOperationException( "The test gave up on this run." );
        }
    }

    private sealed class Store( params string[] ids ) : IMigrationRecordStore
    {
        public HashSet<string> Ids { get; } = new( ids, StringComparer.Ordinal );
        public DateTimeOffset RunOn { get; init; }

        public Task InitializeAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
        public Task<IDisposable> CreateLockAsync() => Task.FromResult<IDisposable>( new FakeLock() );
        public Task<bool> ExistsAsync( string recordId ) => Task.FromResult( Ids.Contains( recordId ) );
        public Task<MigrationRecord> ReadAsync( string recordId ) => Task.FromResult( Ids.Contains( recordId ) ? new MigrationRecord { Id = recordId, RunOn = RunOn } : null );

        public Task DeleteAsync( string recordId )
        {
            Ids.Remove( recordId );
            return Task.CompletedTask;
        }

        public Task WriteAsync( string recordId )
        {
            Ids.Add( recordId );
            return Task.CompletedTask;
        }

        public Task<WriteOutcome> WriteAsync( MigrationRecord record, WritePrecondition precondition = WritePrecondition.None, CancellationToken cancellationToken = default )
        {
            Ids.Add( record.Id );
            return Task.FromResult( WriteOutcome.Created );
        }

        public Task<ReadOnlyIdSet> IntersectWithAppliedAsync( IEnumerable<string> candidateIds, CancellationToken cancellationToken = default )
            => Task.FromResult<ReadOnlyIdSet>( candidateIds.Where( Ids.Contains ).ToHashSet( StringComparer.Ordinal ) );
    }
}

// Fixtures. They have a profile, so the suites that scan this whole assembly skip them.

public abstract class LifecycleFixture : Migration
{
    public static readonly List<string> Ran = [];

    public override Task UpAsync( CancellationToken cancellationToken = default ) => Record();
    public override Task DownAsync( CancellationToken cancellationToken = default ) => Record();

    private Task Record()
    {
        // keep the list short when a migration repeats
        if ( Ran.Count < 100 )
            Ran.Add( GetType().Name );

        return Task.CompletedTask;
    }
}

[Migration( 200, "development" )]
public abstract class Short_Profile_Form : LifecycleFixture;

[Migration( 210, null, null, true, "lifecycle-test" )]
public class Valid_Migration : LifecycleFixture;

[Migration( 211, "Missing", null, true, "lifecycle-test" )]
public class Missing_Start_Migration : LifecycleFixture;

[Migration( 212, null, "Missing", true, "lifecycle-test" )]
public class Missing_Stop_Migration : LifecycleFixture;

[Migration( 213, nameof( NotABool ), null, true, "lifecycle-test" )]
public class Wrong_Return_Migration : LifecycleFixture
{
    public Task NotABool() => Task.CompletedTask;
}

[Migration( 214, nameof( WithToken ), null, true, "lifecycle-test" )]
public class With_Parameters_Migration : LifecycleFixture
{
    public Task<bool> WithToken( CancellationToken cancellationToken ) => Task.FromResult( true );
}

[Migration( 215, nameof( Hidden ), null, true, "lifecycle-test" )]
public class Private_Method_Migration : LifecycleFixture
{
    private Task<bool> Hidden() => Task.FromResult( true );
}

[Migration( 216, "Missing", null, true, "lifecycle-test", Cron = "0 * * * *" )]
public class Cron_With_Unused_Name_Migration : LifecycleFixture;

[Migration( 217, "Missing", null, true, "lifecycle-test" )]
public class Interface_With_Unused_Name_Migration : LifecycleFixture, IContinuousMigration
{
    public Task<bool> StartAsync( CancellationToken cancellationToken = default ) => Task.FromResult( true );
    public Task<bool> StopAsync( CancellationToken cancellationToken = default ) => Task.FromResult( true );
}

[Migration( 218, nameof( Ready ), null, true, "lifecycle-test" )]
public class Overloaded_Start_Migration : LifecycleFixture
{
    public Task<bool> Ready() => Task.FromResult( true );
    public Task<bool> Ready( CancellationToken cancellationToken ) => Task.FromResult( false );
}

[Migration( 219, nameof( Ready ), null, true, "lifecycle-test" )]
public class Start_Never_Ready_Migration : LifecycleFixture
{
    public Task<bool> Ready() => Task.FromResult( false );
}

[Migration( 220, null, nameof( Done ), true, "lifecycle-test" )]
public class Stop_Never_Done_Migration : LifecycleFixture
{
    public Task<bool> Done() => Task.FromResult( false );
}

[Migration( 221, "Missing", null, true, "lifecycle-test" )]
public class Missing_Start_After_Cron_Migration : LifecycleFixture;
