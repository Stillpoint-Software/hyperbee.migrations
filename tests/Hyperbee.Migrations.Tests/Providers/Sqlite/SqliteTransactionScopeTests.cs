using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Providers.Sqlite.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.Sqlite;

// ADR-0028 Tier-2 apply for SQLite: the migration body and the journal write share
// one connection and one transaction, so a rollback leaves neither partial data nor
// a ledger row.
[TestClass]
public class SqliteTransactionScopeTests
{
    private static SqliteRecordStore CreateStore( SqliteTempDatabase database ) =>
        new( database.Factory, new SqliteMigrationOptions(), NullLogger<SqliteRecordStore>.Instance );

    private static MigrationRecord Record( string id ) => new()
    {
        Id = id,
        RunOn = DateTimeOffset.UtcNow,
        Checksum = "sha256:abc",
        Kind = MigrationRecordKind.Migration
    };

    // MUTANT KILLED: make SqliteRecordStore.WriteAsync ignore
    // MigrationContext.AmbientTransaction and open its own connection. The ledger row
    // then commits on that separate connection and survives the body's rollback,
    // which is exactly the torn state Tier 2 exists to prevent. (With a file
    // database the independent write also blocks on SQLITE_BUSY while the ambient
    // transaction holds the write lock, so the mutant fails loudly either way.)
    [TestMethod]
    public async Task RolledBackScope_LeavesNeitherDataNorALedgerRow()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        var scope = await store.BeginTransactionAsync();
        var ambient = (SqliteMigrationTransaction) scope;

        await using ( scope )
        using ( MigrationContext.Push( new MigrationContext { AmbientTransaction = scope } ) )
        {
            // The body.
            await using ( var command = ambient.Connection.CreateCommand() )
            {
                command.Transaction = ambient.Transaction;
                command.CommandText = "CREATE TABLE widget (id INTEGER PRIMARY KEY); INSERT INTO widget (id) VALUES (1)";
                await command.ExecuteNonQueryAsync();
            }

            // The journal write, enrolled in the same transaction.
            ( await store.WriteAsync( Record( "1000.widgets" ), WritePrecondition.MustNotExist ) )
                .Should().Be( WriteOutcome.Created );

            await scope.RollbackAsync();
        }

        database.ScalarCount( "SELECT count(*) FROM sqlite_master WHERE name = 'widget'" ).Should().Be( 0 );
        database.ScalarCount( "SELECT count(*) FROM migration_ledger" ).Should().Be( 0 );
    }

    // The committed counterpart, so the rollback test above cannot pass by the scope
    // never doing anything at all.
    //
    // MUTANT KILLED: make CommitAsync a no-op. Both assertions below flip to zero.
    [TestMethod]
    public async Task CommittedScope_KeepsBothDataAndLedgerRow()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        var scope = await store.BeginTransactionAsync();
        var ambient = (SqliteMigrationTransaction) scope;

        await using ( scope )
        using ( MigrationContext.Push( new MigrationContext { AmbientTransaction = scope } ) )
        {
            await using ( var command = ambient.Connection.CreateCommand() )
            {
                command.Transaction = ambient.Transaction;
                command.CommandText = "CREATE TABLE widget (id INTEGER PRIMARY KEY); INSERT INTO widget (id) VALUES (1)";
                await command.ExecuteNonQueryAsync();
            }

            await store.WriteAsync( Record( "1000.widgets" ), WritePrecondition.MustNotExist );

            await scope.CommitAsync();
        }

        database.ScalarCount( "SELECT count(*) FROM widget" ).Should().Be( 1 );
        database.ScalarCount( "SELECT count(*) FROM migration_ledger" ).Should().Be( 1 );
    }

    // MUTANT KILLED: drop the _completed guard from SqliteMigrationTransaction. The
    // second RollbackAsync then throws InvalidOperationException on a completed
    // transaction, and the runner calls Rollback in its catch after a failed commit.
    [TestMethod]
    public async Task RollbackAsync_IsIdempotent()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        await using var scope = await store.BeginTransactionAsync();

        await scope.RollbackAsync();
        await scope.RollbackAsync(); // no throw
    }

    // The resource runner is the other half of the enrollment contract: the body runs
    // through it, not through hand-written commands.
    //
    // MUTANT KILLED: make SqliteResourceRunner open its own connection instead of
    // reading MigrationContext.AmbientTransaction. The CREATE TABLE then commits
    // independently and `widget_from_resource` survives the rollback.
    [TestMethod]
    public async Task ResourceRunner_EnrollsInTheAmbientTransaction()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        var runner = new SqliteResourceRunner<SqliteResourceMigration>(
            database.Factory, NullLogger<SqliteResourceMigration>.Instance );

        var scope = await store.BeginTransactionAsync();

        await using ( scope )
        using ( MigrationContext.Push( new MigrationContext { AmbientTransaction = scope } ) )
        {
            await runner.AllSqlFromAsync( CancellationToken.None );
            await scope.RollbackAsync();
        }

        database.ScalarCount( "SELECT count(*) FROM sqlite_master WHERE name = 'widget_from_resource'" ).Should().Be( 0 );
    }

    // And the same resource with no ambient transaction, so the test above cannot
    // pass because the resource never ran.
    [TestMethod]
    public async Task ResourceRunner_RunsOnItsOwnConnection_WithoutAnAmbientTransaction()
    {
        using var database = new SqliteTempDatabase();
        var store = CreateStore( database );
        await store.InitializeAsync();

        var runner = new SqliteResourceRunner<SqliteResourceMigration>(
            database.Factory, NullLogger<SqliteResourceMigration>.Instance );

        await runner.AllSqlFromAsync( CancellationToken.None );

        database.ScalarCount( "SELECT count(*) FROM widget_from_resource" ).Should().Be( 1 );
    }
}
