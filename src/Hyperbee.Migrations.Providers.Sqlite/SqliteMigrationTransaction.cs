using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Providers.Sqlite;

// ADR-0028 Tier-2 scope for SQLite: owns a single open SqliteConnection +
// SqliteTransaction for the duration of one migration. Published on
// MigrationContext.AmbientTransaction so SqliteResourceRunner (the body) and
// SqliteRecordStore (the journal write) enroll their commands in the same
// transaction. The runner commits on success, rolls back on failure, and always
// disposes. SQLite is fully transactional for DDL and DML alike, so a clean
// rollback leaves neither partial schema/data nor a ledger row (fail-clean).
internal sealed class SqliteMigrationTransaction : IMigrationTransactionScope
{
    public SqliteConnection Connection { get; }
    public SqliteTransaction Transaction { get; }

    private int _completed;

    private SqliteMigrationTransaction( SqliteConnection connection, SqliteTransaction transaction )
    {
        Connection = connection;
        Transaction = transaction;
    }

    public static async Task<SqliteMigrationTransaction> CreateAsync( SqliteConnectionFactory connectionFactory, CancellationToken cancellationToken )
    {
        var connection = await connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        try
        {
            // Deferred: SQLite allows one writer per database, and the driver's default is
            // BEGIN IMMEDIATE, which takes that write lock before the body runs. A code
            // migration that opens its own connection from SqliteConnectionFactory would
            // then wait on the lock its own runner holds until it failed with SQLITE_BUSY.
            // Deferred takes the lock at this connection's first write instead: the first
            // resource script, or the journal row when the body wrote elsewhere.
            var transaction = connection.BeginTransaction( deferred: true );
            return new SqliteMigrationTransaction( connection, transaction );
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait( false );
            throw;
        }
    }

    public async Task CommitAsync()
    {
        if ( Interlocked.Exchange( ref _completed, 1 ) == 0 )
            await Transaction.CommitAsync().ConfigureAwait( false );
    }

    public async Task RollbackAsync()
    {
        // Idempotent: the runner calls Rollback in its catch even if a prior
        // Commit ran (the guard makes the second call a no-op). Disposing an
        // uncommitted transaction also rolls back, so this is belt-and-suspenders.
        if ( Interlocked.Exchange( ref _completed, 1 ) == 0 )
            await Transaction.RollbackAsync().ConfigureAwait( false );
    }

    public async ValueTask DisposeAsync()
    {
        await Transaction.DisposeAsync().ConfigureAwait( false );
        await Connection.DisposeAsync().ConfigureAwait( false );
    }
}
