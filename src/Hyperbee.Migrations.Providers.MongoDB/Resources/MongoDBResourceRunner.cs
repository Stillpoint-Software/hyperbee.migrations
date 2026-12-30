using System.Text.Json.Nodes;
using Hyperbee.Migrations.Providers.MongoDB.Parsers;
using Hyperbee.Migrations.Resources;
using Hyperbee.Migrations.Wait;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Hyperbee.Migrations.Providers.MongoDB.Resources;

public class MongoDBResourceRunner<TMigration>
    where TMigration : Migration
{
    private readonly IMongoClient _client;
    private readonly ILogger _logger;
    private readonly MongoDBStatementExecutor _statements;

    public MongoDBResourceRunner(
        IMongoClient client,
        ILogger<TMigration> logger )
    {
        _client = client;
        _logger = logger;
        _statements = new MongoDBStatementExecutor( client, logger );
    }

    // statements

    public Task StatementsFromAsync( string resourceName, CancellationToken cancellationToken = default )
    {
        return StatementsFromAsync( new[] { resourceName }, default, cancellationToken );
    }

    public Task StatementsFromAsync( string resourceName, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        return StatementsFromAsync( new[] { resourceName }, timeout, cancellationToken );
    }

    public Task StatementsFromAsync( string[] resourceNames, CancellationToken cancellationToken = default )
    {
        return StatementsFromAsync( resourceNames, default, cancellationToken );
    }

    public async Task StatementsFromAsync( string[] resourceNames, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        static IEnumerable<MongoStatementItem> ReadResources( string migrationName, params string[] resourceNames )
        {
            var parser = new MongoStatementParser();

            foreach ( var resourceName in resourceNames )
            {
                var content = ResourceHelper.GetResource<TMigration>( $"{migrationName}.{resourceName}" );
                var format = ResourceFormatDetector.Classify( resourceName );

                if ( format == ResourceFormat.JsonArray )
                {
                    var node = JsonNode.Parse( content );
                    var statements = node!["statements"]!
                        .AsArray()
                        .Select( x => x["statement"]?.ToString() )
                        .Where( x => x != null );

                    foreach ( var statement in statements )
                        yield return parser.ParseStatement( statement );
                }
                else
                {
                    foreach ( var item in parser.ParseScript( content ) )
                        yield return item;
                }
            }
        }

        ThrowIfNoResourceLocationFor();

        var migrationName = Migration.VersionedName<TMigration>();

        using var tts = TimeoutTokenSource.CreateTokenSource( timeout );
        using var lts = CancellationTokenSource.CreateLinkedTokenSource( tts.Token, cancellationToken );
        var operationCancelToken = lts.Token;

        foreach ( var statementItem in ReadResources( migrationName, resourceNames ) )
        {
            operationCancelToken.ThrowIfCancellationRequested();

            await _statements.ExecuteAsync( statementItem, operationCancelToken ).ConfigureAwait( false );
        }
    }

    // documents

    public async Task DocumentsFromAsync( string[] resourcePaths, CancellationToken cancellationToken = default )
    {
        var migrationName = Migration.VersionedName<TMigration>();

        foreach ( var item in ReadResources() )
        {
            try
            {
                var db = _client.GetDatabase( item.Location.Database );

                var collection = db.GetCollection<BsonDocument>( item.Location.Collection );
                var document = BsonDocument.Parse( item.Content );
                await collection.InsertOneAsync( document, options: new InsertOneOptions { BypassDocumentValidation = false }, cancellationToken ).ConfigureAwait( false );
            }
            catch ( Exception ex )
            {
                _logger.LogError( ex, "Error executing document: `{json}`", item.Content );
                throw;
            }
        }

        return;

        static DocumentItem CreateDocumentItem( string resourcePath, string document )
        {
            // validate resource path and split into database and collection parts

            var resourceParts = resourcePath.Split( '/' );
            var count = resourceParts.Length;

            if ( count != 2 )
                throw new ArgumentException( "Invalid resource path. Path must be in the form 'database/collection'.", nameof( resourcePaths ) );

            var databaseName = resourceParts[0];
            var collectionName = resourceParts[1];

            var location = new Location( databaseName, collectionName );

            return new DocumentItem( location, document );
        }

        IEnumerable<DocumentItem> ReadResources()
        {
            foreach ( var resourcePath in resourcePaths )
            {
                // Enumerate all embedded resources under <migrationName>/<resourcePath>/.
                // The trailing '.' on the prefix prevents StartsWith from matching a sibling
                // path that shares a leading substring (e.g. "users" vs "users_archive").
                var resourcePrefix = ResourceHelper.GetResourceName<TMigration>( $"{migrationName}.{resourcePath}." );
                var resourceNames = ResourceHelper
                    .GetResourceNames<TMigration>()
                    .Where( x => x.StartsWith( resourcePrefix, StringComparison.OrdinalIgnoreCase ) )
                    .OrderBy( x => x, StringComparer.Ordinal );

                foreach ( var resourceName in resourceNames )
                {
                    _logger.LogInformation( " - Resource: [{resource}]", resourceName );

                    var document = ResourceHelper.GetResource<TMigration>( resourceName, fullyQualified: true );
                    yield return CreateDocumentItem( resourcePath, document );
                }
            }
        }
    }

    // helpers

    private static void ThrowIfNoResourceLocationFor()
    {
        var exists = typeof( TMigration )
            .Assembly
            .GetCustomAttributes( typeof( ResourceLocationAttribute ), false )
            .Cast<ResourceLocationAttribute>()
            .Any();

        if ( !exists )
            throw new NotSupportedException( $"Missing required assembly attribute: {nameof( ResourceLocationAttribute )}." );
    }

    private record Location( string Database, string Collection );

    private record DocumentItem( Location Location, string Content );
}
