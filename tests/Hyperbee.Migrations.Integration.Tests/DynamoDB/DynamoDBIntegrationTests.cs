using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hyperbee.Migrations.Integration.Tests.DynamoDB.Resources;
using Hyperbee.Migrations.Providers.DynamoDB;
using Hyperbee.Migrations.Tests.LongRun;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Integration.Tests.DynamoDB;

#if INTEGRATIONS

// The registration an application writes, the real runner and store, and DynamoDB Local.
[TestClass]
// Gating (ADR-0031): one light container, no image build.
[TestCategory( "Gating" )]
public class DynamoDBIntegrationTests
{
    private const string Ledger = DynamoDBMigrationOptions.DefaultMigrationTable;

    private IAmazonDynamoDB _client;
    private readonly List<string> _log = [];
    private readonly BackfillProbe _backfill = new();

    [TestInitialize]
    public async Task Setup() => _client = await DynamoDBTestDatabase.CreateClientAsync();

    [TestCleanup]
    public void Cleanup() => _client?.Dispose();

    // ---- runner -------------------------------------------------------------

    [TestMethod]
    public async Task First_run_applies_every_migration_and_the_second_applies_none()
    {
        for ( var run = 1; run <= 2; run++ )
        {
            await RunAsync( typeof( SeedUsers ), typeof( CreateUsers ) );

            var users = await ItemsAsync( "users" );
            CollectionAssert.AreEquivalent( new[] { "1", "2", "3" }, users.Select( x => x["id"].S ).ToArray(), $"run {run}" );
            Assert.AreEqual( "7", users.Single( x => x["id"].S == "3" )["age"].N );
            Assert.AreEqual( "41", users.Single( x => x["id"].S == "1" )["age"].N );
            Assert.AreEqual( 2, ( await ItemsAsync( Ledger ) ).Count, "two records, no sentinel and no lock" );
        }

        var expiry = await _client.DescribeTimeToLiveAsync( "users" );
        Assert.AreEqual( "expires", expiry.TimeToLiveDescription.AttributeName );
    }

    [TestMethod]
    public async Task Down_runs_the_inverse_and_removes_the_record()
    {
        await RunAsync( typeof( CreateUsers ), typeof( SeedUsers ) );

        await RunAsync( options =>
        {
            options.Direction = Direction.Down;
            options.ToVersion = 2000;
        }, typeof( CreateUsers ), typeof( SeedUsers ) );

        Assert.AreEqual( 0, ( await ItemsAsync( "users" ) ).Count );
        Assert.AreEqual( 1, ( await ItemsAsync( Ledger ) ).Count );
    }

    [TestMethod]
    public async Task A_failed_script_stops_the_next_run()
    {
        await Assert.ThrowsAsync<AmazonDynamoDBException>( () => RunAsync( typeof( BrokenScript ) ) );

        var tables = ( await _client.ListTablesAsync() ).TableNames;
        CollectionAssert.AreEquivalent( new[] { Ledger, "half_done" }, tables, "the rest of the script must not run" );

        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( BrokenScript ) ) );
    }

    [TestMethod]
    public async Task A_script_can_run_again()
    {
        await RunAsync( typeof( CreateUsers ), typeof( ReplacesIndex ) );

        var table = ( await _client.DescribeTableAsync( "users" ) ).Table;
        Assert.AreEqual( "by_full_name", table.GlobalSecondaryIndexes.Single().IndexName );
        CollectionAssert.AreEquivalent( new[] { Ledger, "users" }, ( await _client.ListTablesAsync() ).TableNames );
    }

    [TestMethod]
    public async Task A_squash_is_recorded_without_running_where_its_range_is_applied()
    {
        await RunAsync( typeof( CreateUsers ), typeof( SeedUsers ) );

        await RunAsync( typeof( CreateUsers ), typeof( SeedUsers ), typeof( SquashedUsers ) );

        var squash = ( await ItemsAsync( Ledger ) ).Single( x => x["kind"].N == "1" );
        CollectionAssert.AreEquivalent( new[] { "1000", "2000" }, squash["replaces"].NS );
    }

    [TestMethod]
    public async Task Runners_that_start_together_apply_each_migration_once()
    {
        await Task.WhenAll( Enumerable.Range( 0, 6 ).Select( _ => Task.Run( () => RunAsync( typeof( CreateUsers ), typeof( SeedUsers ) ) ) ) );

        Assert.AreEqual( 2, ( await ItemsAsync( Ledger ) ).Count );
        Assert.AreEqual( 1, _log.Count( x => x.StartsWith( "CreateTable users" ) ) );
    }

    // ---- large tables -------------------------------------------------------

    // The size of the table does not matter here. What matters is that the work takes many
    // batches, so that something can happen between them.
    private const int People = 1000;
    private const int AllBatches = People / BackfillFullName.BatchSize + 1;

    [TestMethod]
    public async Task An_attribute_is_filled_in_batches_while_the_application_writes()
    {
        await CreatePeopleAsync();
        _backfill.AfterBatch = async batch =>
        {
            if ( batch != 3 )
                return;

            // The new application writes both the old attributes and the new one.
            foreach ( var id in Enumerable.Range( 1, 50 ) )
                await PutPersonAsync( id, "Changed", fullName: true );
        };

        await RunAsync( typeof( BackfillFullName ) );

        var people = await ItemsAsync( "person" );
        Assert.AreEqual( People, people.Count( x => x["full_name"].S == $"{x["first_name"].S} {x["last_name"].S}" ) );
        Assert.AreEqual( 50, people.Count( x => x["full_name"].S.EndsWith( " Changed" ) ) );
    }

    [TestMethod]
    public async Task A_stopped_backfill_continues_without_repeating_work()
    {
        await CreatePeopleAsync();
        using var shutdown = new CancellationTokenSource();
        _backfill.AfterBatch = batch => batch == 4 ? shutdown.CancelAsync() : Task.CompletedTask;

        // The runner logs a cancellation and returns.
        await RunAsync( null, shutdown.Token, typeof( BackfillFullName ) );

        Assert.AreEqual( 4 * BackfillFullName.BatchSize, ( await ItemsAsync( "person" ) ).Count( x => x.ContainsKey( "full_name" ) ), "finished batches stay" );

        // The runner cannot know that this migration may run again. An operator says so.
        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( BackfillFullName ) ) );
        await RunAsync( options => options.ForceResume = true, typeof( BackfillFullName ) );

        Assert.AreEqual( People, ( await ItemsAsync( "person" ) ).Count( x => x.ContainsKey( "full_name" ) ) );
        Assert.AreEqual( People, _backfill.Items, "no item may be copied twice" );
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

            await Task.Delay( 2500 );
            await RunAsync( typeof( BackfillFullName ) );
            batchesDuringSecondRun = _backfill.Batches - batch;
        };

        await RunAsync( options => options.LockMaxLifetime = TimeSpan.FromSeconds( 1 ), typeof( BackfillFullName ) );

        Assert.AreEqual( 0, batchesDuringSecondRun );
        Assert.AreEqual( 0, _log.Count( x => x.Contains( "Lock expired" ) ), "the first runner kept the lock" );
        Assert.AreEqual( People, _backfill.Items );
        Assert.IsTrue( _backfill.Batches is AllBatches or AllBatches - 1 );
    }

    private async Task CreatePeopleAsync()
    {
        await _client.CreateTableAsync( new CreateTableRequest
        {
            TableName = "person",
            AttributeDefinitions = [new AttributeDefinition( "id", ScalarAttributeType.N )],
            KeySchema = [new KeySchemaElement( "id", KeyType.HASH )],
            BillingMode = BillingMode.PAY_PER_REQUEST
        } );

        await Task.WhenAll( Enumerable.Range( 1, People ).Select( id => PutPersonAsync( id, $"Last{id}", fullName: false ) ) );
    }

    private Task PutPersonAsync( int id, string lastName, bool fullName )
    {
        var item = new Dictionary<string, AttributeValue>
        {
            ["id"] = new() { N = id.ToString() },
            ["first_name"] = new( $"First{id}" ),
            ["last_name"] = new( lastName )
        };

        if ( fullName )
            item["full_name"] = new( $"First{id} {lastName}" );

        return _client.PutItemAsync( "person", item );
    }

    // ---- ledger -------------------------------------------------------------

    [TestMethod]
    public async Task InitializeAsync_can_run_beside_itself()
    {
        var store = Store();
        await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( _ => Task.Run( () => store.InitializeAsync() ) ) );
        await store.InitializeAsync();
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
            Replaces = [2000, 1000]
        };

        Assert.AreEqual( WriteOutcome.Created, await store.WriteAsync( record ) );

        var read = await store.ReadAsync( record.Id );
        Assert.AreEqual( record.RunOn, read.RunOn );
        Assert.AreEqual( "abc", read.Checksum );
        Assert.AreEqual( MigrationRecordKind.Squash, read.Kind );
        CollectionAssert.AreEqual( new long[] { 1000, 2000 }, read.Replaces );
        Assert.IsNull( await store.ReadAsync( "missing" ) );

        await store.DeleteAsync( record.Id );
        Assert.IsFalse( await store.ExistsAsync( record.Id ) );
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
    public async Task Intersections_cover_every_kind_and_large_inputs()
    {
        var store = await InitializedStoreAsync();
        await store.WriteAsync( new MigrationRecord { Id = "squash", Kind = MigrationRecordKind.Squash, Replaces = [1, 2] } );
        await store.WriteAsync( InProgressRecord.Build( "interrupted" ) );
        var sentinel = InProgressRecord.IdFor( "interrupted" );

        var applied = await store.IntersectWithAppliedAsync( Enumerable.Range( 0, 250 ).Select( i => $"absent.{i}" ).Prepend( "squash" ).Append( sentinel ) );
        var squashed = await store.IntersectWithSquashedAsync( Enumerable.Range( 2, 250 ).Select( i => (long) i ) );

        CollectionAssert.AreEquivalent( new[] { "squash", sentinel }, applied.ToArray() );
        CollectionAssert.AreEqual( new[] { 2L }, squashed.ToArray() );
        Assert.AreEqual( 0, ( await store.IntersectWithAppliedAsync( [] ) ).Count );
    }

    // ---- lock ---------------------------------------------------------------

    [TestMethod]
    [DataRow( false, DisplayName = "free" )]
    [DataRow( true, DisplayName = "expired" )]
    public async Task A_lock_has_one_winner( bool expired )
    {
        var store = await InitializedStoreAsync();

        for ( var round = 0; round < 15; round++ )
        {
            if ( expired )
                await LeaveExpiredLockAsync();

            var locks = await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( _ => Task.Run( () => TryLockAsync( store ) ) ) );

            Assert.AreEqual( 1, locks.Count( x => x != null ), $"round {round}" );
            Assert.IsNull( await TryLockAsync( store ), "the winner still holds it" );
            locks.Single( x => x != null ).Dispose();
            Assert.AreEqual( 0, ( await ItemsAsync( Ledger ) ).Count );
        }

        Assert.AreEqual( expired ? 15 : 0, _log.Count( x => x.Contains( "Lock expired" ) ) );
    }

    [TestMethod]
    public async Task Disposing_a_lost_lock_leaves_the_successors_lock()
    {
        var store = await InitializedStoreAsync();
        var first = await store.CreateLockAsync();
        await LeaveExpiredLockAsync();
        using var second = await store.CreateLockAsync();

        first.Dispose();

        Assert.IsNull( await TryLockAsync( store ) );
    }

    [TestMethod]
    public async Task A_database_error_is_the_inner_exception()
    {
        var thrown = await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( Store().CreateLockAsync );

        Assert.IsInstanceOfType<AmazonDynamoDBException>( thrown.InnerException );
    }

    private Task LeaveExpiredLockAsync() =>
        _client.PutItemAsync( Ledger, new Dictionary<string, AttributeValue>
        {
            ["record_id"] = new( DynamoDBMigrationOptions.DefaultLockName ),
            ["owner"] = new( "gone" ),
            ["release_on"] = new() { N = DateTimeOffset.UtcNow.AddSeconds( -1 ).ToUnixTimeMilliseconds().ToString() }
        } );

    // ---- helpers ------------------------------------------------------------

    private Task RunAsync( params Type[] migrations ) => RunAsync( null, migrations );

    private Task RunAsync( Action<DynamoDBMigrationOptions> configure, params Type[] migrations ) =>
        RunAsync( configure, CancellationToken.None, migrations );

    private async Task RunAsync( Action<DynamoDBMigrationOptions> configure, CancellationToken cancellationToken, params Type[] migrations ) =>
        await Host( configure, migrations ).GetRequiredService<DynamoDBMigrationRunner>().RunAsync( cancellationToken );

    private IMigrationRecordStore Store() => Host( null ).GetRequiredService<IMigrationRecordStore>();

    private async Task<IMigrationRecordStore> InitializedStoreAsync()
    {
        var store = Store();
        await store.InitializeAsync();
        return store;
    }

    private ServiceProvider Host( Action<DynamoDBMigrationOptions> configure, params Type[] migrations )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging( logging => logging.AddProvider( new ListLogger( _log ) ) );
        services.AddSingleton( _client );
        services.AddSingleton( _backfill );
        services.AddDynamoDBMigrations( options =>
        {
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( DynamoDBFixture.Profile );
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

    private async Task<List<Dictionary<string, AttributeValue>>> ItemsAsync( string table )
    {
        var items = new List<Dictionary<string, AttributeValue>>();
        var request = new ScanRequest { TableName = table, ConsistentRead = true };

        do
        {
            var page = await _client.ScanAsync( request );
            items.AddRange( page.Items ?? [] );
            request.ExclusiveStartKey = page.LastEvaluatedKey;
        } while ( request.ExclusiveStartKey is { Count: > 0 } );

        return items;
    }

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
// Gating (ADR-0031): one light container, seconds to run.
[TestCategory( "Gating" )]
public class DynamoDBLongRunTests : LongRunTests
{
    private static IAmazonDynamoDB _client;

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context ) => _client = await DynamoDBTestDatabase.CreateClientAsync();

    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( _client );
        services.AddDynamoDBMigrations( options =>
        {
            options.TableName = run;
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}

#endif
