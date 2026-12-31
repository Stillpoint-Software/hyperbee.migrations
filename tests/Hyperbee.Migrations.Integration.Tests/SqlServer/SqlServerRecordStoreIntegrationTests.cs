using Hyperbee.Migrations.Integration.Tests.SqlServer.Resources;
using Hyperbee.Migrations.Providers.SqlServer;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

[TestClass]
// Gating (ADR-0031): the shared SQL Server container, no image build.
[TestCategory( "Gating" )]
public class SqlServerRecordStoreIntegrationTests
{
    // One database for the class and a schema for each test, because creating a database
    // takes seconds.
    private static SqlServerTestDatabase _database;
    private readonly string _schema = $"s{Guid.NewGuid():N}";
    private ServiceProvider _host;
    private SqlServerRecordStore _store;
    private readonly SqlServerTestLog _log = new();

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context ) => _database = await SqlServerTestDatabase.CreateAsync();

    [TestInitialize]
    public async Task Setup()
    {
        _host = _database.Host( options => options.SchemaName = _schema, _log );
        _store = _host.GetRequiredService<SqlServerRecordStore>();
        await _store.InitializeAsync();
    }

    [TestCleanup]
    public async Task Cleanup() => await _host.DisposeAsync();

    // ---- initialize ---------------------------------------------------------

    [TestMethod]
    public async Task InitializeAsync_can_run_again_and_beside_itself_on_a_new_schema()
    {
        await _store.InitializeAsync();

        for ( var round = 0; round < 5; round++ )
        {
            var schema = $"{_schema}_{round}";
            await using var host = _database.Host( options => options.SchemaName = schema );
            var store = host.GetRequiredService<SqlServerRecordStore>();

            await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( _ => Task.Run( () => store.InitializeAsync() ) ) );

            Assert.IsTrue( await _database.TableExistsAsync( $"{schema}.ledger" ) );
        }
    }

    // ---- ledger -------------------------------------------------------------

    [TestMethod]
    public async Task A_record_reads_back_as_written()
    {
        var record = new MigrationRecord
        {
            Id = "record.5000.squash",
            RunOn = new DateTimeOffset( 2026, 12, 29, 10, 30, 0, TimeSpan.FromHours( -8 ) ),
            Checksum = "abc",
            Kind = MigrationRecordKind.Squash,
            Replaces = [2000, 1000]
        };

        Assert.AreEqual( WriteOutcome.Created, await _store.WriteAsync( record ) );

        var read = await _store.ReadAsync( record.Id );
        Assert.AreEqual( record.RunOn, read.RunOn );
        Assert.AreEqual( "abc", read.Checksum );
        Assert.AreEqual( MigrationRecordKind.Squash, read.Kind );
        CollectionAssert.AreEqual( new long[] { 1000, 2000 }, read.Replaces );
        Assert.IsNull( await _store.ReadAsync( "missing" ) );
    }

    [TestMethod]
    public async Task MustNotExist_reports_whether_the_existing_row_matches()
    {
        Assert.AreEqual( WriteOutcome.Created, await WriteAsync( "a" ) );
        Assert.AreEqual( WriteOutcome.AlreadyExistsBenign, await WriteAsync( "a" ) );
        Assert.AreEqual( WriteOutcome.PreconditionFailed, await WriteAsync( "b" ) );
        Assert.AreEqual( "a", (await _store.ReadAsync( "id" )).Checksum, "the first row must stay" );

        Task<WriteOutcome> WriteAsync( string checksum ) =>
            _store.WriteAsync( new MigrationRecord { Id = "id", Checksum = checksum }, WritePrecondition.MustNotExist );
    }

    [TestMethod]
    public async Task MustNotExist_has_one_winner_among_concurrent_writers()
    {
        var outcomes = await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( i => Task.Run( () =>
            _store.WriteAsync( new MigrationRecord { Id = "id", Checksum = $"{i}" }, WritePrecondition.MustNotExist ) ) ) );

        Assert.AreEqual( 1, outcomes.Count( x => x == WriteOutcome.Created ) );
        Assert.AreEqual( 11, outcomes.Count( x => x == WriteOutcome.PreconditionFailed ) );
    }

    [TestMethod]
    public async Task An_unconditional_write_replaces_the_row_and_what_it_replaces()
    {
        await _store.WriteAsync( new MigrationRecord { Id = "id", Kind = MigrationRecordKind.Squash, Replaces = [1, 2] } );
        await _store.WriteAsync( new MigrationRecord { Id = "id", Kind = MigrationRecordKind.Squash, Replaces = [3] } );

        CollectionAssert.AreEqual( new long[] { 3 }, (await _store.ReadAsync( "id" )).Replaces );
        Assert.AreEqual( 1, await _database.LedgerCountAsync( _schema ) );
    }

    [TestMethod]
    public async Task Delete_removes_the_row_and_what_it_replaces()
    {
        await _store.WriteAsync( new MigrationRecord { Id = "id", Kind = MigrationRecordKind.Squash, Replaces = [1] } );
        await _store.DeleteAsync( "id" );
        await _store.DeleteAsync( "id" );

        Assert.IsFalse( await _store.ExistsAsync( "id" ) );
        Assert.AreEqual( 0, await _database.ScalarAsync<int>( $"SELECT COUNT(*) FROM {_schema}.ledger_replaces" ) );
    }

    [TestMethod]
    public async Task Ids_compare_exactly_whatever_the_collation_of_the_database()
    {
        await _store.WriteAsync( "Record.A" );

        Assert.IsTrue( await _store.ExistsAsync( "Record.A" ) );
        Assert.IsFalse( await _store.ExistsAsync( "record.a" ) );
        await _store.WriteAsync( "record.a" );
    }

    [TestMethod]
    public async Task An_id_that_does_not_fit_is_refused_instead_of_cut()
    {
        await Assert.ThrowsExactlyAsync<SqlException>( () => _store.WriteAsync( new string( 'x', 256 ) ) );

        Assert.AreEqual( 0, await _database.LedgerCountAsync( _schema ) );
    }

    [TestMethod]
    public async Task IntersectWithApplied_finds_every_kind_across_parameter_batches()
    {
        await _store.WriteAsync( "applied" );
        await _store.WriteAsync( InProgressRecord.Build( "interrupted" ) );
        var sentinel = InProgressRecord.IdFor( "interrupted" );

        var candidates = Enumerable.Range( 0, 2500 ).Select( i => $"absent.{i}" ).Prepend( "applied" ).Append( sentinel );
        var found = await _store.IntersectWithAppliedAsync( candidates );

        CollectionAssert.AreEquivalent( new[] { "applied", sentinel }, found.ToArray() );
        Assert.AreEqual( 0, (await _store.IntersectWithAppliedAsync( [] )).Count );
    }

    [TestMethod]
    public async Task IntersectWithSquashed_counts_only_squash_rows()
    {
        await _store.WriteAsync( new MigrationRecord { Id = "squash", Kind = MigrationRecordKind.Squash, Replaces = [1, 2] } );
        await _store.WriteAsync( RecoveryRecord.Build( 9, "prod", [3L] ) );

        var found = await _store.IntersectWithSquashedAsync( Enumerable.Range( 2, 2500 ).Select( i => (long) i ) );

        CollectionAssert.AreEqual( new[] { 2L }, found.ToArray() );
    }

    // ---- transaction (ADR-0028) ---------------------------------------------

    [TestMethod]
    [DataRow( true )]
    [DataRow( false )]
    public async Task Body_and_journal_commit_or_roll_back_together( bool commit )
    {
        await using ( var scope = (SqlServerMigrationTransaction) await _store.BeginTransactionAsync() )
        {
            using ( MigrationContext.Push( new MigrationContext { AmbientTransaction = scope } ) )
            {
                await using var command = new SqlCommand( $"CREATE TABLE {_schema}.body (id int)", scope.Connection, scope.Transaction );
                await command.ExecuteNonQueryAsync();
                await _store.WriteAsync( new MigrationRecord { Id = "journal" } );
                Assert.IsTrue( await _store.ExistsAsync( "journal" ), "reads use the transaction too" );
            }

            await (commit ? scope.CommitAsync() : scope.RollbackAsync());
        }

        Assert.AreEqual( commit, await _database.TableExistsAsync( $"{_schema}.body" ) );
        Assert.AreEqual( commit, await _store.ExistsAsync( "journal" ) );
    }

    // ---- lock ---------------------------------------------------------------

    [TestMethod]
    public async Task A_live_lock_is_refused_and_a_released_one_is_not()
    {
        using ( await _store.CreateLockAsync() )
            await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( _store.CreateLockAsync );

        Assert.AreEqual( 0, await LockCountAsync() );
        (await _store.CreateLockAsync()).Dispose();
        Assert.IsFalse( _log.Any( x => x.Contains( "Lock expired" ) ), "nothing expired" );
    }

    // With no row to update, every runner tries to insert. The losers must be refused, not
    // fail on the primary key or a deadlock.
    [TestMethod]
    public async Task A_free_lock_has_one_winner()
    {
        for ( var round = 0; round < 30; round++ )
        {
            var locks = await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( _ => Task.Run( TryLockAsync ) ) );

            Assert.AreEqual( 1, locks.Count( x => x != null ), $"round {round}" );
            locks.Single( x => x != null ).Dispose();
        }
    }

    [TestMethod]
    public async Task An_expired_lock_has_one_winner_which_logs_the_takeover()
    {
        for ( var round = 0; round < 10; round++ )
        {
            await _database.ExecuteAsync(
                $"INSERT INTO {_schema}.ledger_lock VALUES (1, NEWID(), SYSUTCDATETIME(), DATEADD(second, -1, SYSUTCDATETIME()))" );
            _log.Clear();

            var locks = await Task.WhenAll( Enumerable.Range( 0, 12 ).Select( _ => Task.Run( TryLockAsync ) ) );

            Assert.AreEqual( 1, locks.Count( x => x != null ), $"round {round}" );
            Assert.AreEqual( 1, _log.Count( x => x.StartsWith( "Warning" ) && x.Contains( "Lock expired on" ) ) );
            locks.Single( x => x != null ).Dispose();
            Assert.AreEqual( 0, await LockCountAsync() );
        }
    }

    [TestMethod]
    public async Task Disposing_a_lost_lock_leaves_the_successors_row()
    {
        var first = await _store.CreateLockAsync();
        await _database.ExecuteAsync( $"UPDATE {_schema}.ledger_lock SET release_on = DATEADD(second, -1, SYSUTCDATETIME())" );
        using var second = await _store.CreateLockAsync();

        first.Dispose();

        Assert.AreEqual( 1, await LockCountAsync() );
        await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( _store.CreateLockAsync );
    }

    [TestMethod]
    [DataRow( 1.5 )]
    [DataRow( 3600 * 24 * 60 )]
    public async Task The_lock_lasts_as_long_as_configured( double seconds )
    {
        _host.GetRequiredService<SqlServerMigrationOptions>().LockMaxLifetime = TimeSpan.FromSeconds( seconds );

        using var held = await _store.CreateLockAsync();

        Assert.AreEqual(
            (long) (seconds * 1000),
            await _database.ScalarAsync<long>( $"SELECT DATEDIFF_BIG(millisecond, locked_on, release_on) FROM {_schema}.ledger_lock" ) );
    }

    [TestMethod]
    public async Task A_database_error_is_the_inner_exception()
    {
        await _database.ExecuteAsync( $"DROP TABLE {_schema}.ledger_lock" );

        var thrown = await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( _store.CreateLockAsync );

        Assert.IsInstanceOfType<SqlException>( thrown.InnerException );
    }

    private Task<int> LockCountAsync() => _database.ScalarAsync<int>( $"SELECT COUNT(*) FROM {_schema}.ledger_lock" );

    private async Task<IDisposable> TryLockAsync()
    {
        try
        {
            return await _store.CreateLockAsync();
        }
        catch ( MigrationLockUnavailableException ex ) when ( ex.InnerException == null )
        {
            return null; // refused; a database error still fails the test
        }
    }
}

#endif
