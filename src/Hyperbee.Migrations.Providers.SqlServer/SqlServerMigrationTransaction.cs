using Microsoft.Data.SqlClient;

namespace Hyperbee.Migrations.Providers.SqlServer;

// ADR-0028 Tier-2 scope: one open connection and transaction for the duration of one
// migration. SqlServerResourceRunner (the body) and SqlServerRecordStore (the journal
// write) run their commands on it, so both commit or neither does.
internal sealed class SqlServerMigrationTransaction : IMigrationTransactionScope
{
    public SqlConnection Connection { get; }

    // SqlClient detaches a transaction once it has ended, and then silently runs commands
    // that name it outside any transaction. Get the transaction here for each command, so
    // that nothing, the journal row above all, commits after the rest was rolled back.
    public SqlTransaction Transaction =>
        _transaction.Connection != null
            ? _transaction
            : throw new MigrationException(
                "The migration's transaction has already ended, so the rest of the migration cannot run in it. " +
                "Either a script ran COMMIT or ROLLBACK, or the migration caught an error that made SQL Server roll back. " +
                "If a script ran COMMIT, its changes up to that point are in the database, but the migration is not recorded." );

    private readonly SqlTransaction _transaction;
    private int _completed;

    private SqlServerMigrationTransaction( SqlConnection connection, SqlTransaction transaction )
    {
        Connection = connection;
        _transaction = transaction;
    }

    public static async Task<SqlServerMigrationTransaction> CreateAsync( SqlServerConnectionFactory connectionFactory, CancellationToken cancellationToken )
    {
        var connection = await connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        try
        {
            var transaction = (SqlTransaction) await connection.BeginTransactionAsync( cancellationToken ).ConfigureAwait( false );
            return new SqlServerMigrationTransaction( connection, transaction );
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
        // SqlClient accepts this for a transaction that the server has already ended.
        if ( Interlocked.Exchange( ref _completed, 1 ) == 0 )
            await _transaction.RollbackAsync().ConfigureAwait( false );
    }

    public async ValueTask DisposeAsync()
    {
        await _transaction.DisposeAsync().ConfigureAwait( false );
        await Connection.DisposeAsync().ConfigureAwait( false );
    }
}
