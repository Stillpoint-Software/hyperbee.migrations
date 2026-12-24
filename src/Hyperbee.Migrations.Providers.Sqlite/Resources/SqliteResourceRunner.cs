using Hyperbee.Migrations.Resources;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Sqlite.Resources;

public class SqliteResourceRunner<TMigration>
    where TMigration : Migration
{
    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly ILogger _logger;

    public SqliteResourceRunner(
        SqliteConnectionFactory connectionFactory,
        ILogger<TMigration> logger )
    {
        _connectionFactory = connectionFactory;
        _logger = logger;
    }

    // sql

    public Task SqlFromAsync( string resourceName, CancellationToken cancellationToken = default )
    {
        return SqlFromAsync( new[] { resourceName }, default, cancellationToken );
    }

    public Task SqlFromAsync( string resourceName, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        return SqlFromAsync( new[] { resourceName }, timeout, cancellationToken );
    }

    public Task SqlFromAsync( string[] resourceNames, CancellationToken cancellationToken = default )
    {
        return SqlFromAsync( resourceNames, default, cancellationToken );
    }

    public async Task SqlFromAsync( string[] resourceNames, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        var migrationName = Migration.VersionedName<TMigration>();

        await ExecuteAsync( ReadResources(), timeout, cancellationToken ).ConfigureAwait( false );

        return;

        IEnumerable<string> ReadResources()
        {
            foreach ( var resourceName in resourceNames )
            {
                var resource = $"{migrationName}.{resourceName}";
                _logger.LogInformation( " - Resource: [{resource}]", resource );

                var statement = ResourceHelper.GetResource<TMigration>( resource );
                yield return statement;
            }
        }
    }

    public Task AllSqlFromAsync( CancellationToken cancellationToken = default )
    {
        return AllSqlFromAsync( timeout: null, cancellationToken );
    }

    public async Task AllSqlFromAsync( TimeSpan? timeout = null, CancellationToken cancellationToken = default )
    {
        var migrationName = Migration.VersionedName<TMigration>();

        await ExecuteAsync( ReadResources(), timeout, cancellationToken ).ConfigureAwait( false );

        return;

        IEnumerable<string> ReadResources()
        {
            // SQLite accepts both `.sql` (native) and `.pql` (universal script form)
            // as equivalent script-format resources. Filter by extension so this
            // method doesn't pick up adjacent JSON or other non-executable files that
            // may live in a migration's resource folder.
            var resourceNames = ResourceHelper.GetResourceNames<TMigration>( migrationName )
                .Where( static r =>
                    ResourceFormatDetector.EndsWith( r, ".sql" ) ||
                    ResourceFormatDetector.EndsWith( r, ".pql" ) );

            foreach ( var resourceName in resourceNames )
            {
                _logger.LogInformation( " - Resource: [{resource}]", resourceName );

                var statement = ResourceHelper.GetResource<TMigration>( resourceName, true );
                yield return statement;
            }
        }
    }

    // Runs the body on the ambient Tier-2 transaction's connection when one is active
    // for this migration (ADR-0028), so the body enrolls in the same transaction as
    // the journal write; otherwise on its own connection (Tier-1 / non-transactional
    // behavior). Without an ambient transaction the statements of one resource still
    // share a connection, which is what makes SQLite's implicit per-statement
    // transactions cheap.
    private async Task ExecuteAsync( IEnumerable<string> statements, TimeSpan? timeout, CancellationToken cancellationToken )
    {
        var ambient = MigrationContext.Current?.AmbientTransaction as SqliteMigrationTransaction;

        var connection = ambient?.Connection;
        var owned = connection == null;

        if ( owned )
            connection = await _connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        try
        {
            foreach ( var statement in statements )
            {
                await using var command = connection.CreateCommand();
                command.CommandText = statement;
                command.Transaction = ambient?.Transaction;

                if ( timeout.HasValue )
                    command.CommandTimeout = (int) timeout.Value.TotalSeconds;

                try
                {
                    await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
                }
                catch ( Exception ex )
                {
                    _logger.LogError( ex, "Error executing statement: `{statement}`", statement );
                    throw;
                }
            }
        }
        finally
        {
            if ( owned )
                await connection.DisposeAsync().ConfigureAwait( false );
        }
    }
}
