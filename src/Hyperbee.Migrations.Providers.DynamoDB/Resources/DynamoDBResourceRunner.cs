using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.DocumentModel;
using Hyperbee.Migrations.Providers.DynamoDB.Parsers;
using Hyperbee.Migrations.Resources;
using Hyperbee.Migrations.Wait;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.DynamoDB.Resources;

public class DynamoDBResourceRunner<TMigration>
    where TMigration : Migration
{
    private readonly IAmazonDynamoDB _client;
    private readonly ILogger _logger;

    public DynamoDBResourceRunner(
        IAmazonDynamoDB client,
        ILogger<TMigration> logger )
    {
        _client = client;
        _logger = logger;
    }

    // statements

    public Task StatementsFromAsync( string resourceName, CancellationToken cancellationToken = default )
    {
        return StatementsFromAsync( [resourceName], null, cancellationToken );
    }

    public Task StatementsFromAsync( string resourceName, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        return StatementsFromAsync( [resourceName], timeout, cancellationToken );
    }

    public Task StatementsFromAsync( string[] resourceNames, CancellationToken cancellationToken = default )
    {
        return StatementsFromAsync( resourceNames, null, cancellationToken );
    }

    /// <summary>Runs the named <c>.pql</c> scripts from this migration's resource folder, in the order given.</summary>
    /// <param name="resourceNames">File names inside the migration's resource folder.</param>
    /// <param name="timeout">The most time the whole call may take. No limit by default: building an index can take hours.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public async Task StatementsFromAsync( string[] resourceNames, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        if ( resourceNames == null )
            throw new ArgumentNullException( nameof( resourceNames ) );

        // Read every script first, so that a mistake in the last one stops the first.
        var statements = resourceNames.SelectMany( ReadScript ).ToArray();

        using var timeoutSource = TimeoutTokenSource.CreateTokenSource( timeout );
        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource( timeoutSource.Token, cancellationToken );

        var executor = new DynamoDBStatementExecutor( _client, _logger );

        foreach ( var statement in statements )
            await executor.ExecuteAsync( statement, linkedSource.Token ).ConfigureAwait( false );

        static IReadOnlyList<DynamoDBStatement> ReadScript( string resourceName )
        {
            if ( !ResourceFormatDetector.EndsWith( resourceName, ".pql" ) )
                throw new MigrationException( $"`{resourceName}` is not a .pql script." );

            return DynamoDBStatementParser.ParseScript(
                ResourceHelper.GetResource<TMigration>( $"{Migration.VersionedName<TMigration>()}.{resourceName}" ) );
        }
    }

    // documents

    /// <summary>Writes the <c>.json</c> files of each named folder to the table of that name, one item per file.</summary>
    /// <param name="tableNames">Folders inside the migration's resource folder.</param>
    /// <param name="cancellationToken">Cancels the run.</param>
    public async Task DocumentsFromAsync( string[] tableNames, CancellationToken cancellationToken = default )
    {
        if ( tableNames == null )
            throw new ArgumentNullException( nameof( tableNames ) );

        foreach ( var tableName in tableNames )
        {
            // The dot at the end keeps `users` from matching `users_archive`.
            var prefix = ResourceHelper.GetResourceName<TMigration>( $"{Migration.VersionedName<TMigration>()}.{tableName}." );
            var resources = ResourceHelper
                .GetResourceNames<TMigration>()
                .Where( name => name.StartsWith( prefix, StringComparison.OrdinalIgnoreCase ) )
                .OrderBy( name => name, StringComparer.Ordinal )
                .ToArray();

            if ( resources.Length == 0 )
                throw new MigrationException( $"There are no resources under `{prefix}`." );

            foreach ( var resource in resources )
            {
                _logger.LogInformation( " - Resource: [{resource}]", resource );

                var item = Document.FromJson( ResourceHelper.GetResource<TMigration>( resource, fullyQualified: true ) ).ToAttributeMap();
                await _client.PutItemAsync( tableName, item, cancellationToken ).ConfigureAwait( false );
            }
        }
    }
}
