using Hyperbee.Migrations.Resources;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.SqlServer.Resources;

public class SqlServerResourceRunner<TMigration>
    where TMigration : Migration
{
    private readonly SqlServerConnectionFactory _connectionFactory;
    private readonly ILogger _logger;

    public SqlServerResourceRunner(
        SqlServerConnectionFactory connectionFactory,
        ILogger<TMigration> logger )
    {
        _connectionFactory = connectionFactory;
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
    /// <param name="timeout">The command timeout of each batch. Zero means no limit.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public Task SqlFromAsync( string[] resourceNames, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( resourceNames );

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
    /// <param name="timeout">The command timeout of each batch. Zero means no limit.</param>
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

    // Runs on the ambient Tier-2 transaction when the runner started one (ADR-0028), so the
    // scripts commit or roll back with the journal row. Otherwise all scripts of the call
    // share one connection of their own.
    private async Task ExecuteAsync( IEnumerable<string> resources, TimeSpan? timeout, CancellationToken cancellationToken )
    {
        var ambient = MigrationContext.Current?.AmbientTransaction as SqlServerMigrationTransaction;

        if ( ambient != null )
        {
            await ExecuteAsync( ambient.Connection, ambient, resources, timeout, cancellationToken ).ConfigureAwait( false );
            return;
        }

        await using var connection = await _connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        // Nothing rolls back here, so do not let a batch carry on after a statement in it
        // fails, which is SQL Server's default for many errors.
        await using ( var command = new SqlCommand( "SET XACT_ABORT ON", connection ) )
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );

        await ExecuteAsync( connection, null, resources, timeout, cancellationToken ).ConfigureAwait( false );
    }

    private async Task ExecuteAsync(
        SqlConnection connection,
        SqlServerMigrationTransaction ambient,
        IEnumerable<string> resources,
        TimeSpan? timeout,
        CancellationToken cancellationToken )
    {
        foreach ( var resource in resources )
        {
            _logger.LogInformation( " - Resource: [{resource}]", resource );

            foreach ( var batch in SqlServerBatchSplitter.Split( ResourceHelper.GetResource<TMigration>( resource, fullyQualified: true ) ) )
            {
                try
                {
                    for ( var i = 0; i < batch.Count; i++ )
                    {
                        await using var command = new SqlCommand( batch.Text, connection, ambient?.Transaction );

                        if ( timeout.HasValue )
                            command.CommandTimeout = ToCommandTimeoutSeconds( timeout.Value );

                        await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
                    }
                }
                catch ( SqlException ex ) when ( cancellationToken.IsCancellationRequested )
                {
                    // SqlClient reports a canceled command as a failed one.
                    throw new OperationCanceledException( ex.Message, ex, cancellationToken );
                }
                catch ( Exception ex )
                {
                    // The server counts lines from the start of the batch, not of the file.
                    _logger.LogError( ex, "Error executing the batch at line {line} of [{resource}]: `{batch}`", batch.Line, resource, batch.Text );
                    throw;
                }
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
