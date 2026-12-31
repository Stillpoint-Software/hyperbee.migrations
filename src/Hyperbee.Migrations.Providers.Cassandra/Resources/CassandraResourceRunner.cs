using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Parsers;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Cassandra.Resources;

/// <summary>Runs the CQL scripts that are embedded next to a migration.</summary>
public class CassandraResourceRunner<TMigration>
    where TMigration : Migration
{
    private readonly ISession _session;
    private readonly ILogger _logger;

    public CassandraResourceRunner( ISession session, ILogger<TMigration> logger )
    {
        _session = session;
        _logger = logger;
    }

    public Task CqlFromAsync( string resourceName, CancellationToken cancellationToken = default ) =>
        CqlFromAsync( [resourceName], null, cancellationToken );

    public Task CqlFromAsync( string resourceName, TimeSpan? timeout, CancellationToken cancellationToken = default ) =>
        CqlFromAsync( [resourceName], timeout, cancellationToken );

    public Task CqlFromAsync( string[] resourceNames, CancellationToken cancellationToken = default ) =>
        CqlFromAsync( resourceNames, null, cancellationToken );

    /// <summary>Runs the named scripts from this migration's resource folder, in the order given.</summary>
    /// <param name="resourceNames">File names inside the migration's resource folder.</param>
    /// <param name="timeout">How long to wait for each statement. Zero means no limit.</param>
    /// <param name="cancellationToken">Stops before the next statement.</param>
    public Task CqlFromAsync( string[] resourceNames, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        if ( resourceNames == null )
            throw new ArgumentNullException( nameof( resourceNames ) );

        var migrationName = Migration.VersionedName<TMigration>();

        return ExecuteAsync(
            resourceNames.Select( name => ResourceHelper.GetResourceName<TMigration>( $"{migrationName}.{name}" ) ),
            timeout,
            cancellationToken );
    }

    public Task AllCqlFromAsync( CancellationToken cancellationToken = default ) =>
        AllCqlFromAsync( null, cancellationToken );

    /// <summary>Runs every <c>.cql</c> and <c>.pql</c> file in this migration's resource folder, sorted by name.</summary>
    /// <param name="timeout">How long to wait for each statement. Zero means no limit.</param>
    /// <param name="cancellationToken">Stops before the next statement.</param>
    public Task AllCqlFromAsync( TimeSpan? timeout, CancellationToken cancellationToken = default ) =>
        ExecuteAsync(
            ResourceHelper.GetResourceNames<TMigration>( Migration.VersionedName<TMigration>() )
                .Where( static name => ResourceFormatDetector.EndsWith( name, ".cql" ) || ResourceFormatDetector.EndsWith( name, ".pql" ) ),
            timeout,
            cancellationToken );

    private async Task ExecuteAsync( IEnumerable<string> resources, TimeSpan? timeout, CancellationToken cancellationToken )
    {
        // Split everything first, so that a script the splitter refuses stops the migration
        // before it changes something.
        var scripts = resources
            .Select( name => (Name: name, Statements: CqlScript.Split( ResourceHelper.GetResource<TMigration>( name, fullyQualified: true ) )) )
            .ToArray();

        foreach ( var (name, statements) in scripts )
        {
            _logger.LogInformation( " - Resource: [{resource}]", name );

            foreach ( var text in statements )
            {
                var statement = new SimpleStatement( text );

                if ( timeout is { } limit )
                    statement.SetReadTimeoutMillis( limit <= TimeSpan.Zero ? int.MaxValue : (int) Math.Min( int.MaxValue, Math.Ceiling( limit.TotalMilliseconds ) ) );

                try
                {
                    await _session.ExecuteAndAgreeAsync( statement, _logger, cancellationToken ).ConfigureAwait( false );
                }
                catch ( DriverException ex )
                {
                    _logger.LogError( ex, "Error executing [{resource}]: {statement}", name, text );
                    throw;
                }
            }
        }
    }
}
