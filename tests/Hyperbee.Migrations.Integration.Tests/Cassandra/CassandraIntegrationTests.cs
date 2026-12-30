using Cassandra;
using Hyperbee.Migrations.Integration.Tests.Cassandra.Resources;
using Hyperbee.Migrations.Providers.Cassandra;
using Hyperbee.Migrations.Tests.LongRun;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Integration.Tests.Cassandra;

#if INTEGRATIONS

[TestClass]
// Gating (ADR-0031): one container that starts in seconds, no image build.
[TestCategory( "Gating" )]
[DoNotParallelize]
public class CassandraIntegrationTests() : CassandraProviderTests( CassandraTestServer.Cassandra );

[TestClass]
// Gating (ADR-0031): one container that starts in seconds, no image build.
[TestCategory( "Gating" )]
[DoNotParallelize]
public class CassandraOnScyllaDBIntegrationTests() : CassandraProviderTests( CassandraTestServer.Scylla );

// The registration an application writes, the real runner and store, and a real server.
public abstract class CassandraProviderTests( CassandraTestServer server )
{
    private const string Ledger = "migration.ledger";

    private ISession _session;
    private readonly List<string> _log = [];
    private readonly BackfillProbe _backfill = new();

    [TestInitialize]
    public async Task Setup()
    {
        _session = await server.ConnectAsync();
        await CassandraTestServer.ClearAsync( _session );
    }

    [TestCleanup]
    public void Cleanup() => _session?.Cluster.Dispose();

    // ---- runner -------------------------------------------------------------

    [TestMethod]
    public async Task First_run_applies_every_migration_and_the_second_applies_none()
    {
        for ( var run = 1; run <= 2; run++ )
        {
            await RunAsync( typeof( SeedShop ), typeof( CreateShop ) );

            var names = ( await RowsAsync( "shop.users" ) ).Select( row => row.GetValue<string>( "name" ) ).ToArray();
            CollectionAssert.AreEquivalent( new[] { "O'Brien; -- not a comment", "Ada" }, names, $"run {run}" );
            Assert.AreEqual( 0, ( await RowsAsync( "shop.visits" ) ).Count );
            Assert.AreEqual( 2, ( await RowsAsync( Ledger ) ).Count, "two records and no sentinel" );
            Assert.AreEqual( 0, ( await RowsAsync( "migration.ledger_lock" ) ).Count );
        }
    }

    [TestMethod]
    public async Task Down_runs_the_inverse_and_removes_the_record()
    {
        await RunAsync( typeof( CreateShop ), typeof( SeedShop ) );

        await RunAsync( options =>
        {
            options.Direction = Direction.Down;
            options.ToVersion = 2000;
        }, typeof( CreateShop ), typeof( SeedShop ) );

        Assert.AreEqual( 0, ( await RowsAsync( "shop.users" ) ).Count );
        Assert.AreEqual( 1, ( await RowsAsync( Ledger ) ).Count );
    }

    [TestMethod]
    public async Task A_failed_script_stops_the_next_run()
    {
        await Assert.ThrowsAsync<QueryValidationException>( () => RunAsync( typeof( BrokenShop ) ) );

        Assert.AreEqual( 0, _session.Execute( "SELECT table_name FROM system_schema.tables WHERE keyspace_name = 'shop'" ).Count(), "the rest of the script must not run" );
        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( BrokenShop ) ) );
    }

    [TestMethod]
    public async Task A_squash_is_recorded_without_running_where_its_range_is_applied()
    {
        await RunAsync( typeof( CreateShop ), typeof( SeedShop ) );

        await RunAsync( typeof( CreateShop ), typeof( SeedShop ), typeof( SquashedShop ) );

        var squash = ( await RowsAsync( Ledger ) ).Single( row => row.GetValue<int>( "kind" ) == (int) MigrationRecordKind.Squash );
        CollectionAssert.AreEquivalent( new long[] { 1000, 2000 }, squash.GetValue<long[]>( "replaces" ) );
    }

    [TestMethod]
    public async Task Runners_that_start_together_apply_each_migration_once()
    {
        await Task.WhenAll( Enumerable.Range( 0, 6 ).Select( _ => Task.Run( () => RunAsync( typeof( CreateShop ), typeof( SeedShop ) ) ) ) );

        Assert.AreEqual( 2, ( await RowsAsync( Ledger ) ).Count );
        Assert.AreEqual( 2, ( await RowsAsync( "shop.users" ) ).Count );
    }

    // ---- large tables -------------------------------------------------------

    // The size of the table does not matter here. What matters is that the work takes many
    // batches, so that something can happen between them.
    private const int People = 1000;

    [TestMethod]
    public async Task A_column_is_filled_in_batches_while_the_application_writes()
    {
        await CreatePeopleAsync();
        _backfill.AfterBatch = async batch =>
        {
            if ( batch != 3 )
                return;

            // The new application writes both the old columns and the new one.
            foreach ( var id in Enumerable.Range( 1, 50 ) )
                await PutPersonAsync( id, "Changed", fullName: true );
        };

        await RunAsync( typeof( BackfillFullName ) );

        var people = await RowsAsync( "app.person" );
        Assert.AreEqual( People, people.Count( x => x.GetValue<string>( "full_name" ) == $"{x.GetValue<string>( "first_name" )} {x.GetValue<string>( "last_name" )}" ) );
        Assert.AreEqual( 50, people.Count( x => x.GetValue<string>( "full_name" ).EndsWith( " Changed" ) ) );
    }

    [TestMethod]
    public async Task A_stopped_backfill_continues_without_repeating_work()
    {
        await CreatePeopleAsync();
        using var shutdown = new CancellationTokenSource();
        _backfill.AfterBatch = batch => batch == 4 ? shutdown.CancelAsync() : Task.CompletedTask;

        // The runner logs a cancellation and returns.
        await RunAsync( null, shutdown.Token, typeof( BackfillFullName ) );

        Assert.AreEqual( 4 * BackfillFullName.BatchSize, await CopiedAsync(), "finished batches stay" );

        // The runner cannot know that this migration may run again. An operator says so.
        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( BackfillFullName ) ) );
        await RunAsync( options => options.ForceResume = true, typeof( BackfillFullName ) );

        Assert.AreEqual( People, await CopiedAsync() );
        Assert.AreEqual( People, _backfill.Rows, "no row may be copied twice" );

        async Task<int> CopiedAsync() => ( await RowsAsync( "app.person" ) ).Count( row => row.GetValue<string>( "full_name" ) != null );
    }

    [TestMethod]
    public async Task No_other_runner_starts_while_a_backfill_outlasts_the_lock()
    {
        await CreatePeopleAsync();
        var batchesDuringSecondRun = -1;
        _backfill.AfterBatch = async batch =>
        {
            if ( batch != 3 )
                return;

            await Task.Delay( 4500 );
            await RunAsync( typeof( BackfillFullName ) );
            batchesDuringSecondRun = _backfill.Batches - batch;
        };

        await RunAsync( options => options.LockMaxLifetime = TimeSpan.FromSeconds( 2 ), typeof( BackfillFullName ) );

        Assert.AreEqual( 0, batchesDuringSecondRun );
        Assert.AreEqual( People, _backfill.Rows );
    }

    private async Task CreatePeopleAsync()
    {
        _session.Execute( "CREATE KEYSPACE app WITH replication = {'class': 'SimpleStrategy', 'replication_factor': 1}" );
        _session.Execute( "CREATE TABLE app.person (id int PRIMARY KEY, first_name text, last_name text, full_name text)" );

        await Task.WhenAll( Enumerable.Range( 1, People ).Select( id => PutPersonAsync( id, $"Last{id}", fullName: false ) ) );
    }

    private Task PutPersonAsync( int id, string lastName, bool fullName ) =>
        _session.ExecuteAsync( fullName
            ? new SimpleStatement( "INSERT INTO app.person (id, first_name, last_name, full_name) VALUES (?, ?, ?, ?)", id, $"First{id}", lastName, $"First{id} {lastName}" )
            : new SimpleStatement( "INSERT INTO app.person (id, first_name, last_name) VALUES (?, ?, ?)", id, $"First{id}", lastName ) );

    // ---- ledger -------------------------------------------------------------

    [TestMethod]
    public async Task InitializeAsync_can_run_beside_itself()
    {
        var store = Store();
        await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( _ => Task.Run( () => store.InitializeAsync() ) ) );
        await store.InitializeAsync();
    }

    // A server without room for three copies must still be usable.
    [TestMethod]
    public async Task The_ledger_has_no_more_replicas_than_there_are_nodes()
    {
        await InitializedStoreAsync();

        var replication = _session.Execute( "SELECT replication FROM system_schema.keyspaces WHERE keyspace_name = 'migration'" )
            .Single().GetValue<IDictionary<string, string>>( 0 );

        Assert.AreEqual( "1", replication[CassandraTestServer.DataCenter] );
    }

    [TestMethod]
    public async Task A_record_reads_back_as_written()
    {
        var store = await InitializedStoreAsync();
        var record = new MigrationRecord
        {
            Id = "record.5000.squash",
            RunOn = new DateTimeOffset( 2026, 12, 29, 10, 30, 0, 123, TimeSpan.FromHours( -8 ) ),
            Checksum = "abc",
            Kind = MigrationRecordKind.Squash,
            Replaces = [1000, 2000]
        };

        Assert.AreEqual( WriteOutcome.Created, await store.WriteAsync( record ) );

        var read = await store.ReadAsync( record.Id );
        Assert.AreEqual( record.RunOn, read.RunOn );
        Assert.AreEqual( "abc", read.Checksum );
        Assert.AreEqual( MigrationRecordKind.Squash, read.Kind );
        CollectionAssert.AreEqual( record.Replaces, read.Replaces );
        Assert.IsNull( await store.ReadAsync( "missing" ) );

        await store.DeleteAsync( record.Id );
        Assert.IsFalse( await store.ExistsAsync( record.Id ) );
    }

    [TestMethod]
    public async Task A_record_can_be_replaced()
    {
        var store = await InitializedStoreAsync();
        await store.WriteAsync( new MigrationRecord { Id = "id", Checksum = "a", Kind = MigrationRecordKind.Squash, Replaces = [1] } );

        await store.WriteAsync( new MigrationRecord { Id = "id" } );

        var read = await store.ReadAsync( "id" );
        Assert.IsNull( read.Checksum );
        Assert.AreEqual( MigrationRecordKind.Migration, read.Kind );
        Assert.AreEqual( 0, read.Replaces.Length );
    }

    [TestMethod]
    public async Task MustNotExist_reports_whether_the_existing_record_matches()
    {
        var store = await InitializedStoreAsync();

        Assert.AreEqual( WriteOutcome.Created, await WriteAsync( "a" ) );
        Assert.AreEqual( WriteOutcome.AlreadyExistsBenign, await WriteAsync( "a" ) );
        Assert.AreEqual( WriteOutcome.PreconditionFailed, await WriteAsync( "b" ) );
        Assert.AreEqual( "a", ( await store.ReadAsync( "id" ) ).Checksum, "the first record must stay" );

        Task<WriteOutcome> WriteAsync( string checksum ) =>
            store.WriteAsync( new MigrationRecord { Id = "id", Checksum = checksum }, WritePrecondition.MustNotExist );
    }

    [TestMethod]
    public async Task Intersections_cover_every_kind()
    {
        var store = await InitializedStoreAsync();
        await store.WriteAsync( new MigrationRecord { Id = "squash", Kind = MigrationRecordKind.Squash, Replaces = [1, 2] } );
        await store.WriteAsync( InProgressRecord.Build( "interrupted" ) );
        var sentinel = InProgressRecord.IdFor( "interrupted" );

        var applied = await store.IntersectWithAppliedAsync( ["squash", sentinel, "absent"] );
        var squashed = await store.IntersectWithSquashedAsync( [2, 3] );

        CollectionAssert.AreEquivalent( new[] { "squash", sentinel }, applied.ToArray() );
        CollectionAssert.AreEqual( new[] { 2L }, squashed.ToArray() );
        Assert.AreEqual( 0, ( await store.IntersectWithAppliedAsync( [] ) ).Count );
    }

    // ---- lock ---------------------------------------------------------------

    [TestMethod]
    public async Task A_free_lock_has_one_winner()
    {
        var store = await InitializedStoreAsync();

        for ( var round = 0; round < 10; round++ )
        {
            var locks = await Task.WhenAll( Enumerable.Range( 0, 8 ).Select( _ => Task.Run( () => TryLockAsync( store ) ) ) );

            Assert.AreEqual( 1, locks.Count( x => x != null ), $"round {round}" );
            Assert.IsNull( await TryLockAsync( store ), "the winner still holds it" );
            locks.Single( x => x != null ).Dispose();
        }
    }

    [TestMethod]
    public async Task A_lock_of_a_dead_runner_expires_and_its_late_release_does_no_harm()
    {
        var store = await InitializedStoreAsync();
        var first = await store.CreateLockAsync();

        // What is left of a runner that died: a row that nobody renews.
        _session.Execute( "DELETE FROM migration.ledger_lock WHERE id = 'lock' IF EXISTS" );
        _session.Execute( "INSERT INTO migration.ledger_lock (id, owner) VALUES ('lock', 'gone') IF NOT EXISTS USING TTL 1" );
        Assert.IsNull( await TryLockAsync( store ) );
        await Task.Delay( 2500 );

        using var second = await store.CreateLockAsync();
        first.Dispose();

        Assert.IsNull( await TryLockAsync( store ), "the second lock must stay" );
    }

    // A runner that mistook this for a held lock would skip its migrations with a warning.
    [TestMethod]
    public async Task A_refused_statement_is_not_taken_for_a_held_lock() =>
        await Assert.ThrowsAsync<QueryValidationException>( Store().CreateLockAsync );

    // ---- helpers ------------------------------------------------------------

    private Task RunAsync( params Type[] migrations ) => RunAsync( null, migrations );

    private Task RunAsync( Action<CassandraMigrationOptions> configure, params Type[] migrations ) =>
        RunAsync( configure, CancellationToken.None, migrations );

    private async Task RunAsync( Action<CassandraMigrationOptions> configure, CancellationToken cancellationToken, params Type[] migrations ) =>
        await Host( configure, migrations ).GetRequiredService<CassandraMigrationRunner>().RunAsync( cancellationToken );

    private IMigrationRecordStore Store() => Host( null ).GetRequiredService<IMigrationRecordStore>();

    private async Task<IMigrationRecordStore> InitializedStoreAsync()
    {
        var store = Store();
        await store.InitializeAsync();
        return store;
    }

    private ServiceProvider Host( Action<CassandraMigrationOptions> configure, params Type[] migrations )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging( logging => logging.AddProvider( new ListLogger( _log ) ) );
        services.AddSingleton( _session );
        services.AddSingleton( _backfill );
        services.AddCassandraMigrations( options =>
        {
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( CassandraFixture.Profile );
            configure?.Invoke( options );
        } );
        return services.BuildServiceProvider();
    }

    private static async Task<IDisposable> TryLockAsync( IMigrationRecordStore store )
    {
        try
        {
            return await store.CreateLockAsync();
        }
        catch ( MigrationLockUnavailableException ex ) when ( ex.InnerException == null )
        {
            return null; // refused; a database error still fails the test
        }
    }

    private async Task<List<Row>> RowsAsync( string table ) =>
        ( await _session.ExecuteAsync( new SimpleStatement( $"SELECT * FROM {table}" ) ) ).ToList();

    // Limits discovery to the migrations a test names.
    private sealed class MigrationSet( Type[] types ) : System.Reflection.Assembly
    {
        public override Type[] GetTypes() => types;
    }

    private sealed class ListLogger( List<string> messages ) : ILoggerProvider, ILogger
    {
        public ILogger CreateLogger( string categoryName ) => this;
        public IDisposable BeginScope<TState>( TState state ) => null;
        public bool IsEnabled( LogLevel logLevel ) => true;
        public void Log<TState>( LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter )
        {
            lock ( messages )
                messages.Add( formatter( state, exception ) );
        }
        public void Dispose() { }
    }
}

[TestClass]
// Gating (ADR-0031): one container that starts in seconds, no image build.
[TestCategory( "Gating" )]
[DoNotParallelize]
public class CassandraLongRunTests : LongRunTests
{
    private static ISession _session;

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context ) => _session = await CassandraTestServer.Cassandra.ConnectAsync();

    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( _session );
        services.AddCassandraMigrations( options =>
        {
            options.Keyspace = run;
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}

#endif
