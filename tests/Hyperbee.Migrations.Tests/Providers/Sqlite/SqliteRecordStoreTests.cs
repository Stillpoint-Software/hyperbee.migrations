using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.Sqlite;

// SqliteRecordStore against a real temp-file database. See SqliteTempDatabase for
// why these live in the unit project rather than the integration one.
//
// Each test names the mutant it kills, so a reader can tell coverage from assertion.
[TestClass]
public class SqliteRecordStoreTests
{
    private static SqliteRecordStore CreateStore( SqliteTempDatabase database, SqliteMigrationOptions options = null ) =>
        new( database.Factory, options ?? new SqliteMigrationOptions(), NullLogger<SqliteRecordStore>.Instance );

    private static MigrationRecord Record(
        string id,
        string checksum = "sha256:abc",
        MigrationRecordKind kind = MigrationRecordKind.Migration,
        long[] replaces = null ) => new()
        {
            Id = id,
            RunOn = DateTimeOffset.UtcNow,
            Checksum = checksum,
            Kind = kind,
            Replaces = replaces ?? Array.Empty<long>()
        };

    // ---- InitializeAsync ---------------------------------------------------

    // MUTANT KILLED: drop `IF NOT EXISTS` from any CREATE in CreateMigrationTable.
    // The second InitializeAsync then throws SqliteException "table ... already
    // exists". Verified by editing the DDL and watching this test fail.
    [TestMethod]
    public async Task InitializeAsync_IsIdempotent_AgainstTheSameFile()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );

        await store.InitializeAsync();
        await store.InitializeAsync();

        // All four objects exist exactly once, and the ledger still accepts a write.
        database.ScalarCount(
            "SELECT count(*) FROM sqlite_master WHERE name IN " +
            "('migration_ledger', 'migration_ledger_replaces', 'migration_ledger_lock', 'ix_migration_ledger_replaces_version')" )
            .Should().Be( 4 );

        (await store.WriteAsync( Record( "1000.first" ) )).Should().Be( WriteOutcome.Created );
        (await store.ExistsAsync( "1000.first" )).Should().BeTrue();
    }

    // The adoption path this provider exists for: a ledger table a hand-written
    // runner created, carrying record_id and run_on but neither checksum nor kind.
    // SQLite has no ADD COLUMN IF NOT EXISTS, so InitializeAsync gates each on
    // PRAGMA table_info.
    //
    // MUTANT KILLED: remove either PRAGMA-gated ALTER. The subsequent WriteAsync
    // then throws "table migration_ledger has no column named checksum" (or kind).
    [TestMethod]
    public async Task InitializeAsync_AddsCheckumAndKind_ToAnAdoptedTable()
    {
        using var database = new SqliteTempDatabase();

        await using ( var connection = database.Open() )
        {
            await using var command = connection.CreateCommand();
            command.CommandText =
                "CREATE TABLE migration_ledger (record_id TEXT NOT NULL PRIMARY KEY, run_on TEXT NOT NULL)";
            await command.ExecuteNonQueryAsync();
        }

        var store = CreateStore( database );
        await store.InitializeAsync();

        (await store.WriteAsync( Record( "1000.adopted", checksum: "sha256:adopted" ) ))
            .Should().Be( WriteOutcome.Created );

        var read = await store.ReadAsync( "1000.adopted" );
        read.Checksum.Should().Be( "sha256:adopted" );
        read.Kind.Should().Be( MigrationRecordKind.Migration );
    }

    // ---- WriteAsync preconditions -----------------------------------------

    // MUTANT KILLED: return PreconditionFailed unconditionally on rows == 0 (i.e.
    // drop the checksum re-read). Two runners reconciling the same squash would
    // then both have to be wrong for one to succeed.
    [TestMethod]
    public async Task WriteAsync_MustNotExist_MatchingChecksum_IsBenign()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        var first = await store.WriteAsync( Record( "1000.same", checksum: "sha256:same" ), WritePrecondition.MustNotExist );
        var second = await store.WriteAsync( Record( "1000.same", checksum: "sha256:same" ), WritePrecondition.MustNotExist );

        first.Should().Be( WriteOutcome.Created );
        second.Should().Be( WriteOutcome.AlreadyExistsBenign );

        // The benign loser must not have overwritten the winner's row.
        database.ScalarCount( "SELECT count(*) FROM migration_ledger WHERE record_id = '1000.same'" ).Should().Be( 1 );
    }

    // MUTANT KILLED: use `ON CONFLICT DO UPDATE` on the MustNotExist branch, or
    // return AlreadyExistsBenign without comparing checksums. Either makes a genuine
    // content conflict look like convergence, which is the diagnostic this outcome
    // exists to raise.
    [TestMethod]
    public async Task WriteAsync_MustNotExist_DifferingChecksum_FailsThePrecondition()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        await store.WriteAsync( Record( "1000.drift", checksum: "sha256:original" ), WritePrecondition.MustNotExist );
        var outcome = await store.WriteAsync( Record( "1000.drift", checksum: "sha256:changed" ), WritePrecondition.MustNotExist );

        outcome.Should().Be( WriteOutcome.PreconditionFailed );

        // And the stored row is still the original: a failed precondition writes nothing.
        (await store.ReadAsync( "1000.drift" )).Checksum.Should().Be( "sha256:original" );
    }

    // ---- IntersectWithAppliedAsync ----------------------------------------

    // The contract note on IMigrationRecordStore.IntersectWithAppliedAsync is
    // explicit: the query is kind-agnostic existence by id, because the
    // interruption-safety pre-scan (ADR-0027) finds InProgress sentinels through it.
    //
    // MUTANT KILLED: add `AND kind = 0` to the WHERE clause -- the obvious
    // "optimization", and the one the interface warns against. The sentinel then
    // disappears from the result and an interrupted migration is never detected.
    [TestMethod]
    public async Task IntersectWithAppliedAsync_ReturnsAnInProgressSentinel()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        await store.WriteAsync( Record( "1000.applied" ) );
        await store.WriteAsync( Record( "1001.inflight", kind: MigrationRecordKind.InProgress ) );

        var found = await store.IntersectWithAppliedAsync(
            new[] { "1000.applied", "1001.inflight", "1002.never_ran" } );

        found.Should().BeEquivalentTo( new[] { "1000.applied", "1001.inflight" } );
    }

    // MUTANT KILLED: drop the chunking loop and emit one IN list, or raise
    // MaxParametersPerBatch above SQLite's compiled-in ceiling. The candidate count
    // here (40,000) is past the 32,766 limit of the SQLitePCLRaw bundle this package
    // depends on, so an unchunked statement fails to prepare with
    // "SQLite Error 1: 'too many SQL variables'".
    //
    // Nearly all the candidates are absent, so the test costs 80 queries against a
    // three-row table rather than 40,000 inserts.
    [TestMethod]
    public async Task IntersectWithAppliedAsync_BatchesPastTheParameterCeiling()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        var applied = new[] { "1000.a", "1001.b", "1002.c" };
        foreach ( var id in applied )
            await store.WriteAsync( Record( id ) );

        var candidates = applied
            .Concat( Enumerable.Range( 0, 40_000 ).Select( i => $"{9_000_000 + i}.absent" ) )
            .ToArray();

        var found = await store.IntersectWithAppliedAsync( candidates );

        found.Should().BeEquivalentTo( applied );
    }

    // ---- IntersectWithSquashedAsync ---------------------------------------

    // Transitive squash satisfaction (ADR-0019 A6). SQLite has no array type, so
    // Replaces is a child table and this is a join.
    //
    // MUTANT KILLED (a): change `l.kind = 1` to `l.kind = 0`, or drop the join on
    // the ledger entirely -- a Migration row's child rows would then satisfy
    // versions, which no row of that kind is allowed to have.
    // MUTANT KILLED (b): return the whole child set instead of intersecting with the
    // input -- 1004 below would come back although it was not asked for.
    [TestMethod]
    public async Task IntersectWithSquashedAsync_FindsAVersionThroughASquashRow()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        await store.WriteAsync( Record(
            "1005.squash_1000_to_1004",
            kind: MigrationRecordKind.Squash,
            replaces: [1000L, 1001L, 1002L, 1003L, 1004L] ) );

        // A plain migration whose version is NOT subsumed by any squash.
        await store.WriteAsync( Record( "1006.later" ) );

        var covered = await store.IntersectWithSquashedAsync( [1001L, 1003L, 1006L, 9999L] );

        covered.Should().BeEquivalentTo( new[] { 1001L, 1003L } );
    }

    // MUTANT KILLED: skip the `DELETE FROM replaces` on the upsert path. The stale
    // 1002 child row survives and keeps claiming a version the rewritten squash no
    // longer replaces.
    [TestMethod]
    public async Task WriteAsync_Upsert_ClearsStaleReplacesRows()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        await store.WriteAsync( Record( "1005.squash", kind: MigrationRecordKind.Squash, replaces: [1000L, 1001L, 1002L] ) );
        await store.WriteAsync( Record( "1005.squash", kind: MigrationRecordKind.Squash, replaces: [1000L, 1001L] ) );

        var read = await store.ReadAsync( "1005.squash" );
        read.Replaces.Should().BeEquivalentTo( new[] { 1000L, 1001L } );

        (await store.IntersectWithSquashedAsync( [1002L] )).Should().BeEmpty();
    }

    // MUTANT KILLED: delete only the ledger row and leave the child rows behind.
    // The orphans would then make ReadAsync of a re-written Migration row throw
    // MigrationLedgerIntegrityException (Kind=Migration with a non-empty Replaces).
    [TestMethod]
    public async Task DeleteAsync_RemovesTheReplacesRowsToo()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        await store.WriteAsync( Record( "1005.squash", kind: MigrationRecordKind.Squash, replaces: [1000L, 1001L] ) );
        await store.DeleteAsync( "1005.squash" );

        database.ScalarCount( "SELECT count(*) FROM migration_ledger_replaces" ).Should().Be( 0 );
        (await store.IntersectWithSquashedAsync( [1000L] )).Should().BeEmpty();
    }

    // ---- locking -----------------------------------------------------------

    // MUTANT KILLED: invert the guard in InsertMigrationLock
    // (`WHERE release_on > @now`). A live lock then matches the takeover branch and
    // the second runner acquires it.
    //
    // The guard lives in SQL, not in the client, so acquisition is a single statement
    // and no read-then-write seam remains for two runners to interleave through.
    // Inverting the client-side comparison in the diagnostic read above changes only
    // the log text and is deliberately NOT a mutant this test claims to kill.
    [TestMethod]
    public async Task CreateLockAsync_RefusesASecondLiveLock()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        using var held = await store.CreateLockAsync();

        await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( () => store.CreateLockAsync() );
    }

    // MUTANT KILLED: falsify the guard in InsertMigrationLock
    // (`WHERE release_on < @now AND 0 = 1`), i.e. never take a lock over. A crashed
    // runner's stale row would then block every later run forever.
    [TestMethod]
    public async Task CreateLockAsync_TakesOverAnExpiredLock()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database, new SqliteMigrationOptions { LockMaxLifetime = TimeSpan.FromSeconds( -1 ) } );
        await store.InitializeAsync();

        using ( await store.CreateLockAsync() )
        {
            // The lock it just wrote is already expired, so the next acquire takes it over.
            using var taken = await store.CreateLockAsync();
            taken.Should().NotBeNull();
        }

        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 0 );
    }

    // Acquisition is one statement whose WHERE clause decides the outcome, so a runner
    // whose own lock has already been taken over cannot overwrite the row.
    //
    // MUTANT KILLED: drop `WHERE "{LockTableName}".release_on < @now` from
    // InsertMigrationLock, making takeover unconditional. The stale runner then
    // overwrites the live holder's row and this acquire succeeds instead of throwing.
    //
    // This one passes on the pre-fix code too: there, the pre-read sees the live row
    // and throws, so the mutant above is what pins it. The race itself is reproduced
    // directly by CreateLockAsync_HasOnlyOneWinnerAcrossConcurrentContenders, which
    // fails on the pre-fix code without any mutant.
    [TestMethod]
    public async Task CreateLockAsync_RefusesAStaleRunnerThatLostItsLockToASuccessor()
    {
        using var database = new SqliteTempDatabase();
        var bootstrap = CreateStore( database );
        await bootstrap.InitializeAsync();

        // The stale runner: its lifetime is already past, so its row invites takeover.
        var stale = CreateStore( database, new SqliteMigrationOptions { LockMaxLifetime = TimeSpan.FromSeconds( -1 ) } );
        using var staleHandle = await stale.CreateLockAsync();

        // The successor takes it over and holds a live lock.
        var successor = CreateStore( database );
        using var successorHandle = await successor.CreateLockAsync();

        await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( () => stale.CreateLockAsync() );

        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 1 );
    }

    // Two runners contend for one expired lock, interleaved at the only seam the
    // acquire path has: between the diagnostic read and the acquire statement. The
    // gated runner reads the row as expired, the other runner takes it over, and the
    // gated runner then resolves against the database rather than against what it read.
    // Exactly one of them ends up holding the lock. Deterministic, no sleeps.
    //
    // MUTANT KILLED: let the acquire trust the diagnostic read -- i.e. remove the
    // WHERE guard so a reader that saw "expired" always wins. Both runners then hold
    // the lock, the gated one having overwritten the winner's row.
    //
    // This test pins the ordering; CreateLockAsync_HasOnlyOneWinnerAcrossConcurrentContenders
    // pins the outcome under real contention and fails on the pre-fix code.
    [TestMethod]
    public async Task CreateLockAsync_HasExactlyOneWinnerWhenTakeoverInterleaves()
    {
        using var database = new SqliteTempDatabase();
        var bootstrap = CreateStore( database );
        await bootstrap.InitializeAsync();

        // Leave an expired row for both contenders to find.
        var seed = CreateStore( database, new SqliteMigrationOptions { LockMaxLifetime = TimeSpan.FromSeconds( -1 ) } );
        using var seedHandle = await seed.CreateLockAsync();

        // Contender A: open 1 is the diagnostic read, open 2 is the acquire. Hold it
        // at the acquire, after it has read the row as expired.
        var gated = new GatedConnectionFactory( database.Factory.ConnectionString ) { GateOnOpen = 2 };
        var contenderA = new SqliteRecordStore( gated, new SqliteMigrationOptions(), NullLogger<SqliteRecordStore>.Instance );

        var acquireA = contenderA.CreateLockAsync();
        await gated.Reached;

        // Contender B wins the takeover while A is parked on a stale read.
        var contenderB = CreateStore( database );
        var handleB = await contenderB.CreateLockAsync();

        gated.Release();

        await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( () => acquireA );

        // One row, and it is B's: B's release removes it, which only its owner can do.
        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 1 );
        handleB.Dispose();
        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 0 );
    }

    // SQLite allows one writer, so a lock can expire while a migration's transaction is
    // open. The transaction that records the migration renews it, so that the commit does
    // not let a waiting runner in.
    [TestMethod]
    public async Task WriteAsync_RenewsTheHeldLockInTheSameTransaction()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();
        using var held = await store.CreateLockAsync();

        await using ( var connection = await database.Factory.OpenConnectionAsync() )
        await using ( var command = connection.CreateCommand() )
        {
            command.CommandText = "UPDATE migration_ledger_lock SET release_on = '2000-01-01T00:00:00.0000000Z'";
            await command.ExecuteNonQueryAsync();
        }

        await store.WriteAsync( new MigrationRecord { Id = "record.1", RunOn = DateTimeOffset.UtcNow }, WritePrecondition.None );

        await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( () => CreateStore( database ).CreateLockAsync() );
    }

    // Release is scoped to the acquisition's own owner token, so a runner that
    // outlived its lock cannot delete the row its successor now holds.
    //
    // FAILS ON efe6e60: the disposer ran `DELETE FROM migration_ledger_lock` with no
    // predicate, so the stale runner's dispose removed the successor's row and the
    // count below was 0.
    [TestMethod]
    public async Task DisposingAStaleLock_LeavesTheSuccessorsRow()
    {
        using var database = new SqliteTempDatabase();
        var bootstrap = CreateStore( database );
        await bootstrap.InitializeAsync();

        var stale = CreateStore( database, new SqliteMigrationOptions { LockMaxLifetime = TimeSpan.FromSeconds( -1 ) } );
        var staleHandle = await stale.CreateLockAsync();

        var successor = CreateStore( database );
        var successorHandle = await successor.CreateLockAsync();

        staleHandle.Dispose();

        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 1 );

        // And the survivor is the successor's row, not an orphan: only its owner can
        // delete it.
        successorHandle.Dispose();
        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 0 );
    }

    // Release has to open a connection from a synchronous Dispose. It must still go
    // through SqliteConnectionFactory.OpenConnectionAsync, because that override is
    // where a consumer applies connection-scoped pragmas such as busy_timeout or an
    // encryption key.
    //
    // FAILS ON efe6e60: the disposer did `new SqliteConnection( factory.ConnectionString )`
    // and opened it directly, so the subclass saw no additional open and the count
    // below stayed at the acquire's two.
    [TestMethod]
    public async Task DisposingALock_OpensItsConnectionThroughTheFactory()
    {
        using var database = new SqliteTempDatabase();
        var bootstrap = CreateStore( database );
        await bootstrap.InitializeAsync();

        var counting = new GatedConnectionFactory( database.Factory.ConnectionString );
        var store = new SqliteRecordStore( counting, new SqliteMigrationOptions(), NullLogger<SqliteRecordStore>.Instance );

        var handle = await store.CreateLockAsync();
        var opensAfterAcquire = counting.Opens;

        handle.Dispose();

        counting.Opens.Should().Be( opensAfterAcquire + 1 );
        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 0 );
    }

    // The house pattern for lock contention, as
    // OpenSearchR24cGapFillIntegrationTests.ConcurrentLockAcquire_OnMultiNode_OnlyOneWinner_BoundedTailLatency
    // establishes it: fire N concurrent acquires and assert that exactly one wins.
    // Against a single-statement takeover that outcome is deterministic, so this is a
    // behaviour test rather than a race the suite tolerates.
    //
    // FAILS ON efe6e60: takeover was a read, an unconditional DELETE and an INSERT, so
    // a runner's DELETE removed a row another runner had just taken over and more than
    // one acquire won.
    //
    // The contenders open through a factory that sets busy_timeout, so SQLite's
    // single-writer lock makes them queue rather than fail with SQLITE_BUSY. Without it
    // a loser could fail for the wrong reason and the count would prove nothing.
    [TestMethod]
    public async Task CreateLockAsync_HasOnlyOneWinnerAcrossConcurrentContenders()
    {
        using var database = new SqliteTempDatabase();
        var bootstrap = CreateStore( database );
        await bootstrap.InitializeAsync();

        // One expired row for every contender to find.
        var seed = CreateStore( database, new SqliteMigrationOptions { LockMaxLifetime = TimeSpan.FromSeconds( -1 ) } );
        using var seedHandle = await seed.CreateLockAsync();

        const int n = 8;
        var factory = new BusyTimeoutConnectionFactory( database.Factory.ConnectionString );

        var contenders = Enumerable.Range( 0, n )
            .Select( _ => new SqliteRecordStore( factory, new SqliteMigrationOptions(), NullLogger<SqliteRecordStore>.Instance ) )
            .ToArray();

        var results = await Task.WhenAll( contenders.Select( contender => Task.Run<IDisposable>( async () =>
        {
            try
            {
                return await contender.CreateLockAsync();
            }
            catch ( MigrationLockUnavailableException )
            {
                return null;
            }
        } ) ) );

        results.Count( handle => handle is not null ).Should()
            .Be( 1, "exactly one of {0} concurrent acquires may take over one expired lock", n );

        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 1 );

        // The surviving row belongs to the winner: only its owner token can delete it.
        foreach ( var handle in results )
            handle?.Dispose();

        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" ).Should().Be( 0 );
    }

    // Applies a busy_timeout to every connection the provider opens, which is what
    // SqliteConnectionFactory exists to let a consumer do. SQLite admits one writer at a
    // time; with the default timeout of 0 a second writer fails immediately with
    // SQLITE_BUSY instead of waiting its turn.
    private sealed class BusyTimeoutConnectionFactory( string connectionString ) : SqliteConnectionFactory( connectionString )
    {
        public override async Task<SqliteConnection> OpenConnectionAsync( CancellationToken cancellationToken = default )
        {
            var connection = await base.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout = 10000";
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );

            return connection;
        }
    }

    // ---- options validation ------------------------------------------------

    // Table names are interpolated into SQL because SQLite binds values, not
    // identifiers. MUTANT KILLED: drop the Identifier() guard and a configured name
    // becomes an injection point in the DDL.
    [TestMethod]
    public void Constructor_RejectsATableNameThatIsNotAnIdentifier()
    {
        using var database = new SqliteTempDatabase();

        var act = () => CreateStore( database, new SqliteMigrationOptions { TableName = "ledger\"; DROP TABLE x; --" } );

        act.Should().Throw<ArgumentException>().WithMessage( "*not a valid SQLite table name*" );
    }
}
