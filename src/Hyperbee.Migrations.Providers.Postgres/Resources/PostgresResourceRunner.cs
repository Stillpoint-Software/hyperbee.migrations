using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hyperbee.Migrations.Providers.Postgres.Resources;

public class PostgresResourceRunner<TMigration>
    where TMigration : Migration
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly ILogger _logger;

    public PostgresResourceRunner(
        NpgsqlDataSource dataSource,
        ILogger<TMigration> logger )
    {
        _dataSource = dataSource;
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

    // Creates a command on the ambient Tier-2 transaction's connection when one is
    // active for this migration (ADR-0028) so the body enrolls in the same
    // transaction as the journal write; otherwise a pooled command from the data
    // source (Tier-1 / non-transactional behavior, unchanged).
    // Npgsql counts whole seconds and reads 0 as no timeout at all, so the whole
    // TimeSpan has to be converted and a sub-second timeout has to round up to 1.
    // Reading `Seconds`, the component, turned 5 minutes into no limit and 90
    // seconds into 30.
    private static int ToCommandTimeoutSeconds( TimeSpan timeout ) =>
        timeout <= TimeSpan.Zero
            ? 0
            : (int) Math.Min( int.MaxValue, Math.Ceiling( timeout.TotalSeconds ) );

    private NpgsqlCommand CreateCommand( string statement )
    {
        if ( MigrationContext.Current?.AmbientTransaction is PostgresMigrationTransaction ambient )
            return new NpgsqlCommand( statement, ambient.Connection, ambient.Transaction );
        return _dataSource.CreateCommand( statement );
    }

    public async Task SqlFromAsync( string[] resourceNames, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        var migrationName = Migration.VersionedName<TMigration>();

        foreach ( var statement in ReadResources() )
        {
            await using var command = CreateCommand( statement );

            if ( timeout.HasValue )
            {
                command.CommandTimeout = ToCommandTimeoutSeconds( timeout.Value );
            }

            try
            {
                await command.ExecuteNonQueryAsync( cancellationToken );
            }
            catch ( Exception ex )
            {
                _logger.LogError( ex, "Error executing statement: `{statement}`", statement );
                throw;
            }
        }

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

        foreach ( var statement in ReadResources() )
        {
            await using var command = CreateCommand( statement );

            if ( timeout.HasValue )
            {
                command.CommandTimeout = ToCommandTimeoutSeconds( timeout.Value );
            }

            try
            {
                await command.ExecuteNonQueryAsync( cancellationToken );
            }
            catch ( Exception ex )
            {
                _logger.LogError( ex, "Error executing statement: [{statement}]", statement );
                throw;
            }
        }

        return;

        IEnumerable<string> ReadResources()
        {
            // Postgres accepts both `.sql` (native) and `.pql` (universal
            // script form) as equivalent script-format resources. Filter by
            // extension so this method doesn't pick up adjacent JSON or other
            // non-executable files that may live in a migration's resource folder.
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
}
