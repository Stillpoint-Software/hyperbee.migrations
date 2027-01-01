using System.Globalization;
using Hyperbee.Migrations.Integration.Tests.MySql.Resources;
using Hyperbee.Migrations.Providers.MySql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Hyperbee.Migrations.Integration.Tests.MySql;

#if INTEGRATIONS

// The registration an application writes, the real runner and store, and a real server. Each
// test has a database of its own. Each engine is a subclass, because MySQL and MariaDB share
// a protocol and not an implementation.
public abstract partial class MySqlIntegrationTests
{
    protected abstract string ServerConnectionString { get; }

    private MySqlDataSource _dataSource;
    private readonly List<string> _log = [];
    private readonly BackfillProbe _backfill = new();

    [TestInitialize]
    public async Task Setup()
    {
        var name = $"test_{Guid.NewGuid():N}";

        await using ( var connection = new MySqlConnection( ServerConnectionString ) )
        {
            await connection.OpenAsync();
            await using var command = new MySqlCommand( $"CREATE DATABASE {name}", connection );
            await command.ExecuteNonQueryAsync();
        }

        _dataSource = new MySqlDataSource( new MySqlConnectionStringBuilder( ServerConnectionString ) { Database = name }.ConnectionString );
    }

    [TestCleanup]
    public async Task Cleanup() => await _dataSource.DisposeAsync();

    // ---- runner -------------------------------------------------------------

    [TestMethod]
    public async Task First_run_applies_every_migration_and_the_second_applies_none()
    {
        for ( var run = 1; run <= 2; run++ )
        {
            await RunAsync( typeof( SeedWidgets ), typeof( CreateWidgets ) );

            Assert.AreEqual( 3, await ScalarAsync( "SELECT COUNT(*) FROM widget_names WHERE name = 'seed'" ), $"run {run}" );
            Assert.AreEqual( 2, await ScalarAsync( "SELECT COUNT(*) FROM migration_ledger WHERE checksum IS NOT NULL" ), "and no sentinel" );
            Assert.AreEqual( 0, await LockCountAsync(), "the lock is released" );
        }
    }

    [TestMethod]
    public async Task Down_runs_the_inverse_and_removes_the_ledger_row()
    {
        await RunAsync( typeof( CreateWidgets ), typeof( SeedWidgets ) );

        await RunAsync( options =>
        {
            options.Direction = Direction.Down;
            options.ToVersion = 2000;
        }, typeof( CreateWidgets ), typeof( SeedWidgets ) );

        Assert.AreEqual( 0, await ScalarAsync( "SELECT COUNT(*) FROM widget" ) );
        Assert.AreEqual( 1, await ScalarAsync( "SELECT COUNT(*) FROM migration_ledger" ) );
    }

    // MySQL cannot roll a CREATE TABLE back, so the failure has to be remembered.
    [TestMethod]
    public async Task A_failed_script_stops_the_next_run()
    {
        var failure = await Assert.ThrowsAsync<MySqlException>( () => RunAsync( typeof( BrokenScript ) ) );
        StringAssert.Contains( failure.Message, "no_such_table" );
        Assert.AreEqual( 1, await TableCountAsync( "half_done" ) );
        Assert.AreEqual( 0, await TableCountAsync( "after_the_error" ), "the rest of the script must not run" );
        Assert.AreEqual( 0, await LockCountAsync() );

        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( BrokenScript ) ) );
    }

    [TestMethod]
    public async Task A_transaction_that_a_failed_script_left_open_is_rolled_back()
    {
        await Assert.ThrowsAsync<MySqlException>( () => RunAsync( typeof( CreateWidgets ), typeof( BrokenDataScript ) ) );

        await ExecuteAsync( "SET SESSION innodb_lock_wait_timeout = 2; DELETE FROM widget WHERE name = 'other'" ); // waits for the row if it is still locked
        Assert.AreEqual( 0, await ScalarAsync( "SELECT COUNT(*) FROM widget" ) );
    }

    [TestMethod]
    public async Task A_script_stops_at_its_timeout()
    {
        var failure = await Assert.ThrowsAsync<MySqlException>( () => RunAsync( typeof( SlowScript ) ) );

        Assert.AreEqual( MySqlErrorCode.CommandTimeoutExpired, failure.ErrorCode );
        Assert.AreEqual( 0, await TableCountAsync( "after_the_timeout" ), "the rest of the script must not run" );
    }

    [TestMethod]
    public async Task A_run_that_is_canceled_during_a_script_returns_and_stops_the_next_run()
    {
        using var shutdown = new CancellationTokenSource( TimeSpan.FromMinutes( 2 ) ); // only a limit, so a stuck run ends
        var run = RunAsync( null, shutdown.Token, typeof( CanceledScript ) );

        // The time to reach the script depends on the machine, so wait until the server runs its SLEEP.
        while ( !run.IsCompleted && await SleepingCountAsync() == 0 )
            await Task.Delay( 50 );

        Assert.IsFalse( run.IsCompleted, "the script must be running when the run is canceled" );
        await shutdown.CancelAsync();
        await run;

        Assert.AreEqual( 0, await TableCountAsync( "after_the_cancellation" ), "the rest of the script must not run" );
        Assert.AreEqual( 0, await LockCountAsync() );
        Assert.AreEqual( 0, _log.Count( x => x.Contains( "Error executing" ) ), "a shutdown is not a script error" );

        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( CanceledScript ) ) );
    }

    [TestMethod]
    public async Task A_squash_is_recorded_without_running_where_its_range_is_applied()
    {
        await RunAsync( typeof( CreateWidgets ), typeof( SeedWidgets ) );

        await RunAsync( typeof( CreateWidgets ), typeof( SeedWidgets ), typeof( SquashedWidgets ) );

        Assert.AreEqual( 2, await ScalarAsync( "SELECT COUNT(*) FROM migration_ledger_replaces" ) );
        Assert.AreEqual( 1, await ScalarAsync( "SELECT COUNT(*) FROM migration_ledger WHERE kind = 1" ) );
    }

    [TestMethod]
    public async Task Runners_that_start_together_apply_each_migration_once()
    {
        await Task.WhenAll( Enumerable.Range( 0, 6 ).Select( _ => Task.Run( () => RunAsync( typeof( CreateWidgets ), typeof( SeedWidgets ) ) ) ) );

        Assert.AreEqual( 3, await ScalarAsync( "SELECT COUNT(*) FROM widget" ) );
        Assert.AreEqual( 2, await ScalarAsync( "SELECT COUNT(*) FROM migration_ledger" ) );
    }

    // ---- large tables -------------------------------------------------------

    // The size of the table does not matter here. What matters is that the work takes many
    // batches, so that something can happen between them.
    private const int People = 5000;
    private const int AllBatches = People / BackfillFullName.BatchSize;

    [TestMethod]
    public async Task Columns_are_replaced_in_batches_while_the_application_writes()
    {
        await CreatePeopleAsync();
        _backfill.AfterBatch = async batch =>
        {
            if ( batch != 3 )
                return;

            // A copied row, a row that is still to be copied, and a new row. The timeout fails
            // the test if the finished batches still hold their locks.
            await ExecuteAsync(
                "SET SESSION innodb_lock_wait_timeout = 2; " +
                "UPDATE person SET last_name = 'Changed' WHERE id IN (1, 4000); " +
                "INSERT INTO person (first_name, last_name) VALUES ('New', 'Person');" );
        };

        await RunAsync( typeof( AddFullName ), typeof( BackfillFullName ) );

        Assert.AreEqual( AllBatches, _backfill.Batches );
        Assert.AreEqual( People + 1, await ScalarAsync( "SELECT COUNT(*) FROM person WHERE full_name = CONCAT(first_name, ' ', last_name)" ) );
        Assert.AreEqual( 2, await ScalarAsync( "SELECT COUNT(*) FROM person WHERE full_name LIKE '% Changed'" ) );

        await RunAsync( typeof( AddFullName ), typeof( BackfillFullName ), typeof( DropOldNames ) );

        Assert.AreEqual( 0, await OldColumnCountAsync() );
        Assert.AreEqual( People + 1, await ScalarAsync( "SELECT COUNT(full_name) FROM person" ) );
        Assert.AreEqual( AllBatches, _backfill.Batches, "the copy must not run again" );
    }

    [TestMethod]
    public async Task A_stopped_backfill_continues_without_repeating_work()
    {
        await CreatePeopleAsync();
        using var shutdown = new CancellationTokenSource();
        _backfill.AfterBatch = batch => batch == 8 ? shutdown.CancelAsync() : Task.CompletedTask;

        // The runner logs a cancellation and returns.
        await RunAsync( null, shutdown.Token, typeof( AddFullName ), typeof( BackfillFullName ) );

        Assert.AreEqual( 1, _log.Count( x => x.Contains( "has been canceled" ) ) );
        Assert.AreEqual( 8 * BackfillFullName.BatchSize, await ScalarAsync( "SELECT COUNT(full_name) FROM person" ), "finished batches stay" );

        // The runner cannot know that this migration may run again. An operator says so.
        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( AddFullName ), typeof( BackfillFullName ) ) );
        await RunAsync( options => options.ForceResume = true, typeof( AddFullName ), typeof( BackfillFullName ) );

        Assert.AreEqual( People, await ScalarAsync( "SELECT COUNT(full_name) FROM person" ) );
        Assert.AreEqual( People, _backfill.Rows, "no row may be copied twice" );
    }

    [TestMethod]
    public async Task No_other_runner_starts_while_a_backfill_outlasts_the_lock()
    {
        await CreatePeopleAsync();
        var batchesDuringSecondRun = 0;
        _backfill.AfterBatch = async batch =>
        {
            if ( batch != 3 )
                return;

            await Task.Delay( 2500 );
            await RunAsync( typeof( AddFullName ), typeof( BackfillFullName ) );
            batchesDuringSecondRun = _backfill.Batches - batch;
        };

        await RunAsync( options => options.LockMaxLifetime = TimeSpan.FromSeconds( 1 ), typeof( AddFullName ), typeof( BackfillFullName ) );

        Assert.AreEqual( 0, batchesDuringSecondRun );
        Assert.AreEqual( 0, _log.Count( x => x.Contains( "Lock expired" ) ), "the first runner kept the lock" );
        Assert.AreEqual( AllBatches, _backfill.Batches );
        Assert.AreEqual( People, _backfill.Rows );
    }

    [TestMethod]
    public async Task Old_columns_stay_while_a_row_is_not_copied()
    {
        await CreatePeopleAsync();

        await Assert.ThrowsAsync<MySqlException>( () => RunAsync( typeof( AddFullName ), typeof( DropOldNames ) ) );

        Assert.AreEqual( 2, await OldColumnCountAsync() );
    }

    private Task CreatePeopleAsync() =>
        ExecuteAsync(
            "CREATE TABLE person (id bigint AUTO_INCREMENT PRIMARY KEY, first_name varchar(50) NOT NULL, last_name varchar(50) NOT NULL); " +
            "INSERT INTO person (id, first_name, last_name) VALUES " +
            string.Join( ",", Enumerable.Range( 1, People ).Select( i => $"({i},'First{i}','Last{i}')" ) ) );

    private Task<long> OldColumnCountAsync() =>
        ScalarAsync( "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema = DATABASE() AND table_name = 'person' AND column_name IN ('first_name', 'last_name')" );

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
    }

    [TestMethod]
    public async Task MustNotExist_reports_whether_the_existing_row_matches()
    {
        var store = await InitializedStoreAsync();

        Assert.AreEqual( WriteOutcome.Created, await WriteAsync( "a" ) );
        Assert.AreEqual( WriteOutcome.AlreadyExistsBenign, await WriteAsync( "a" ) );
        Assert.AreEqual( WriteOutcome.PreconditionFailed, await WriteAsync( "b" ) );
        Assert.AreEqual( "a", ( await store.ReadAsync( "id" ) ).Checksum, "the first row must stay" );

        Task<WriteOutcome> WriteAsync( string checksum ) =>
            store.WriteAsync( new MigrationRecord { Id = "id", Checksum = checksum }, WritePrecondition.MustNotExist );
    }

    [TestMethod]
    public async Task An_unconditional_write_and_a_delete_cover_the_replaces_rows()
    {
        var store = await InitializedStoreAsync();
        await store.WriteAsync( new MigrationRecord { Id = "id", Kind = MigrationRecordKind.Squash, Replaces = [1, 2] } );
        await store.WriteAsync( new MigrationRecord { Id = "id", Kind = MigrationRecordKind.Squash, Replaces = [3] } );
        CollectionAssert.AreEqual( new long[] { 3 }, ( await store.ReadAsync( "id" ) ).Replaces );

        await store.DeleteAsync( "id" );

        Assert.IsFalse( await store.ExistsAsync( "id" ) );
        Assert.AreEqual( 0, await ScalarAsync( "SELECT COUNT(*) FROM migration_ledger_replaces" ) );
    }

    [TestMethod]
    public async Task Ids_compare_exactly_and_are_never_cut()
    {
        var store = await InitializedStoreAsync();
        await store.WriteAsync( "Record.A" );

        Assert.IsFalse( await store.ExistsAsync( "record.a" ) );
        await store.WriteAsync( "record.a" );
        await store.WriteAsync( new string( 'x', 255 ) );
        await Assert.ThrowsAsync<MigrationException>( () => store.WriteAsync( new string( 'x', 256 ) ) );
    }

    [TestMethod]
    public async Task Intersections_cover_every_kind_and_large_inputs()
    {
        var store = await InitializedStoreAsync();
        await store.WriteAsync( new MigrationRecord { Id = "squash", Kind = MigrationRecordKind.Squash, Replaces = [1, 2] } );
        await store.WriteAsync( InProgressRecord.Build( "interrupted" ) );
        var sentinel = InProgressRecord.IdFor( "interrupted" );

        var applied = await store.IntersectWithAppliedAsync( Enumerable.Range( 0, 2500 ).Select( i => $"absent.{i}" ).Prepend( "squash" ).Append( sentinel ) );
        var squashed = await store.IntersectWithSquashedAsync( Enumerable.Range( 2, 2500 ).Select( i => (long) i ) );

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
                await ExecuteAsync( "UPDATE migration_ledger_lock SET owner = 'gone', release_on = UTC_TIMESTAMP(6) - INTERVAL 1 SECOND" );

            var locks = await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( _ => Task.Run( () => TryLockAsync( store ) ) ) );

            Assert.AreEqual( 1, locks.Count( x => x != null ), $"round {round}" );
            Assert.IsNull( await TryLockAsync( store ), "the winner still holds it" );
            locks.Single( x => x != null ).Dispose();
            Assert.AreEqual( 0, await LockCountAsync() );
        }

        Assert.AreEqual( expired ? 15 : 0, _log.Count( x => x.Contains( "Lock expired" ) ) );
    }

    [TestMethod]
    public async Task Disposing_a_lost_lock_leaves_the_successors_row()
    {
        var store = await InitializedStoreAsync();
        var first = await store.CreateLockAsync();
        await ExecuteAsync( "UPDATE migration_ledger_lock SET release_on = UTC_TIMESTAMP(6) - INTERVAL 1 SECOND" );
        using var second = await store.CreateLockAsync();

        first.Dispose();

        Assert.AreEqual( 1, await LockCountAsync() );
    }

    [TestMethod]
    [DataRow( 1.5 )]
    [DataRow( 3600 * 24 * 60 )]
    public async Task The_lock_lasts_as_long_as_configured( double seconds )
    {
        var store = Store( options => options.LockMaxLifetime = TimeSpan.FromSeconds( seconds ) );
        await store.InitializeAsync();

        using var held = await store.CreateLockAsync();

        Assert.AreEqual( (long) ( seconds * 1_000_000 ), await ScalarAsync( "SELECT TIMESTAMPDIFF(MICROSECOND, locked_on, release_on) FROM migration_ledger_lock" ) );
    }

    [TestMethod]
    public async Task A_database_error_is_the_inner_exception()
    {
        var thrown = await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( Store().CreateLockAsync );

        Assert.IsInstanceOfType<MySqlException>( thrown.InnerException );
    }

    // ---- helpers ------------------------------------------------------------

    private Task RunAsync( params Type[] migrations ) => RunAsync( null, migrations );

    private Task RunAsync( Action<MySqlMigrationOptions> configure, params Type[] migrations ) =>
        RunAsync( configure, CancellationToken.None, migrations );

    private async Task RunAsync( Action<MySqlMigrationOptions> configure, CancellationToken cancellationToken, params Type[] migrations ) =>
        await Host( configure, migrations ).GetRequiredService<MySqlMigrationRunner>().RunAsync( cancellationToken );

    private IMigrationRecordStore Store( Action<MySqlMigrationOptions> configure = null ) =>
        Host( configure ).GetRequiredService<IMigrationRecordStore>();

    private async Task<IMigrationRecordStore> InitializedStoreAsync()
    {
        var store = Store();
        await store.InitializeAsync();
        return store;
    }

    private ServiceProvider Host( Action<MySqlMigrationOptions> configure, params Type[] migrations )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging( logging => logging.AddProvider( new ListLogger( _log ) ) );
        services.AddSingleton( _dataSource );
        services.AddSingleton( _backfill );
        services.AddMySqlMigrations( options =>
        {
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( MySqlFixture.Profile );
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

    private Task<long> LockCountAsync() => ScalarAsync( "SELECT COUNT(owner) FROM migration_ledger_lock" );

    private Task<long> TableCountAsync( string name ) =>
        ScalarAsync( $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = DATABASE() AND table_name = '{name}'" );

    private Task<long> SleepingCountAsync() =>
        ScalarAsync( "SELECT COUNT(*) FROM information_schema.processlist WHERE db = DATABASE() AND state = 'User sleep'" );

    private async Task<long> ScalarAsync( string sql )
    {
        await using var connection = await _dataSource.OpenConnectionAsync();
        await using var command = new MySqlCommand( sql, connection );
        return Convert.ToInt64( await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture );
    }

    private async Task ExecuteAsync( string sql )
    {
        await using var connection = await _dataSource.OpenConnectionAsync();
        await using var command = new MySqlCommand( sql, connection );
        await command.ExecuteNonQueryAsync();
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
// Gating (ADR-0031): one container, no image build.
[TestCategory( "Gating" )]
public class MySqlServerTests : MySqlIntegrationTests
{
    private static string _connectionString;
    protected override string ServerConnectionString => _connectionString;

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context )
    {
        var container = new Testcontainers.MySql.MySqlBuilder( "mysql:8.4" ).WithUsername( "root" ).WithCleanUp( true ).Build();
        await container.StartAsync();
        _connectionString = container.GetConnectionString();
    }
}

[TestClass]
// Gating (ADR-0031): one container, no image build.
[TestCategory( "Gating" )]
public class MariaDbServerTests : MySqlIntegrationTests
{
    private static string _connectionString;
    protected override string ServerConnectionString => _connectionString;

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context )
    {
        var container = new Testcontainers.MariaDb.MariaDbBuilder( "mariadb:11.8" ).WithUsername( "root" ).WithCleanUp( true ).Build();
        await container.StartAsync();
        _connectionString = container.GetConnectionString();
    }
}

#endif
