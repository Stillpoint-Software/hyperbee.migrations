using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Hyperbee.Migrations.Providers.MySql.Resources;

public class MySqlResourceRunner<TMigration>
    where TMigration : Migration
{
    private readonly MySqlDataSource _dataSource;
    private readonly ILogger _logger;

    public MySqlResourceRunner(
        MySqlDataSource dataSource,
        ILogger<TMigration> logger )
    {
        _dataSource = dataSource;
        _logger = logger;
    }

    public Task SqlFromAsync( string resourceName, CancellationToken cancellationToken = default )
    {
        return SqlFromAsync( [resourceName], null, cancellationToken );
    }

    public Task SqlFromAsync( string resourceName, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        return SqlFromAsync( [resourceName], timeout, cancellationToken );
    }

    public Task SqlFromAsync( string[] resourceNames, CancellationToken cancellationToken = default )
    {
        return SqlFromAsync( resourceNames, null, cancellationToken );
    }

    /// <summary>Runs the named scripts from this migration's resource folder, in the order given.</summary>
    /// <param name="resourceNames">File names inside the migration's resource folder.</param>
    /// <param name="timeout">The command timeout of each script. Zero means no limit.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public Task SqlFromAsync( string[] resourceNames, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        if ( resourceNames == null )
            throw new ArgumentNullException( nameof( resourceNames ) );

        var migrationName = Migration.VersionedName<TMigration>();

        return ExecuteAsync(
            resourceNames.Select( name => ResourceHelper.GetResourceName<TMigration>( $"{migrationName}.{name}" ) ),
            timeout,
            cancellationToken );
    }

    public Task AllSqlFromAsync( CancellationToken cancellationToken = default )
    {
        return AllSqlFromAsync( null, cancellationToken );
    }

    /// <summary>Runs every <c>.sql</c> and <c>.pql</c> file in this migration's resource folder, sorted by name.</summary>
    /// <param name="timeout">The command timeout of each script. Zero means no limit.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public Task AllSqlFromAsync( TimeSpan? timeout = null, CancellationToken cancellationToken = default )
    {
        var resources = ResourceHelper
            .GetResourceNames<TMigration>( Migration.VersionedName<TMigration>() )
            .Where( static name =>
                ResourceFormatDetector.EndsWith( name, ".sql" ) ||
                ResourceFormatDetector.EndsWith( name, ".pql" ) );

        return ExecuteAsync( resources, timeout, cancellationToken );
    }

    private async Task ExecuteAsync( IEnumerable<string> resources, TimeSpan? timeout, CancellationToken cancellationToken )
    {
        // One connection for the whole call, so that session settings carry over.
        await using var connection = await _dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        foreach ( var resource in resources )
        {
            _logger.LogInformation( " - Resource: [{resource}]", resource );

            await using var command = new MySqlCommand( ResourceHelper.GetResource<TMigration>( resource, fullyQualified: true ), connection );

            if ( timeout.HasValue )
                command.CommandTimeout = ToCommandTimeoutSeconds( timeout.Value );

            try
            {
                await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
            }
            catch ( Exception ex ) when ( !cancellationToken.IsCancellationRequested )
            {
                _logger.LogError( ex, "Error executing [{resource}]", resource );
                throw;
            }
        }
    }

    // CommandTimeout is in whole seconds and 0 means no limit, so a fraction of a second
    // must round up to 1 instead of down to "wait forever".
    // Timeout.InfiniteTimeSpan is negative.
    private static int ToCommandTimeoutSeconds( TimeSpan timeout ) =>
        timeout <= TimeSpan.Zero
            ? 0
            : (int) Math.Min( int.MaxValue, Math.Ceiling( timeout.TotalSeconds ) );
}
