using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Couchbase.Core.Exceptions;
using Couchbase.Core.IO.Transcoders;
using Couchbase.Extensions.DependencyInjection;
using Couchbase.KeyValue;
using Couchbase.Management.Buckets;
using Hyperbee.Migrations.Providers.Couchbase.Parsers;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Hyperbee.Migrations.Resources;
using Hyperbee.Migrations.Wait;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Couchbase.Resources;

public class CouchbaseResourceRunner<TMigration>
    where TMigration : Migration
{
    private const string DefaultName = "_default";

    private readonly IClusterProvider _clusterProvider;
    private readonly ICouchbaseRestApiService _restApiService;
    private readonly ILogger _logger;

    public CouchbaseResourceRunner( IClusterProvider clusterProvider, ICouchbaseRestApiService restApiService, ILogger<TMigration> logger )
    {
        _clusterProvider = clusterProvider;
        _restApiService = restApiService;
        _logger = logger;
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
        // resourceName => name/bucket/statement-resource.json

        static IEnumerable<StatementItem> ReadResources( string migrationName, params string[] resourceNames )
        {
            var parser = new StatementParser();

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

        var clusterHelper = await _clusterProvider.GetClusterHelperAsync();

        using var tts = TimeoutTokenSource.CreateTokenSource( timeout );
        using var lts = CancellationTokenSource.CreateLinkedTokenSource( tts.Token, cancellationToken );
        var operationCancelToken = lts.Token;

        var executor = new CouchbaseStatementExecutor( clusterHelper, _restApiService, _logger );

        foreach ( var statementItem in ReadResources( migrationName, resourceNames ) )
        {
            operationCancelToken.ThrowIfCancellationRequested();

            await executor.ExecuteAsync( statementItem, operationCancelToken ).ConfigureAwait( false );
        }
    }

    // documents

    private record DocumentItem( KeyspaceRef Keyspace, string Id, string Content );

    public Task DocumentsFromAsync( string resourcePath, CancellationToken cancellationToken = default )
    {
        return DocumentsFromAsync( new[] { resourcePath }, default, cancellationToken );
    }

    public Task DocumentsFromAsync( string resourcePath, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        return DocumentsFromAsync( new[] { resourcePath }, timeout, cancellationToken );
    }

    public Task DocumentsFromAsync( string[] resourcePaths, CancellationToken cancellationToken = default )
    {
        return DocumentsFromAsync( resourcePaths, default, cancellationToken );
    }

    public async Task DocumentsFromAsync( string[] resourcePaths, TimeSpan? timeout, CancellationToken cancellationToken = default )
    {
        // resourcePath => bucket[/scope]/collection

        static DocumentItem CreateDocumentItem( string resourcePath, JsonNode node, JsonSerializerOptions options )
        {
            var keyspace = ParseDocumentPath( resourcePath );

            // read document data and extract id

            var id = node["id"]!.GetValue<string>();
            var content = node.ToJsonString( options );

            return new DocumentItem( keyspace, id, content );
        }

        IEnumerable<DocumentItem> ReadResources( string migrationName, params string[] resourcePaths )
        {
            foreach ( var resourcePath in resourcePaths )
            {
                var resourcePrefix = ResourceHelper.GetResourceName<TMigration>( $"{migrationName}.{resourcePath}." ); // add trailing '.' to ensure StartsWith doesn't find false positives
                var resourceNames = ResourceHelper.GetResourceNames<TMigration>().Where( x => x.StartsWith( resourcePrefix, StringComparison.OrdinalIgnoreCase ) );

                var options = new JsonSerializerOptions
                {
                    AllowTrailingCommas = true,
                    PropertyNameCaseInsensitive = true,
                    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
                };

                foreach ( var resourceName in resourceNames )
                {
                    var json = ResourceHelper.GetResource<TMigration>( resourceName, fullyQualified: true );
                    var node = JsonNode.Parse( json );

                    switch ( node )
                    {
                        case JsonObject:
                            {
                                yield return CreateDocumentItem( resourcePath, node, options );
                                break;
                            }
                        case JsonArray:
                            {
                                foreach ( var item in node.AsArray() )
                                    yield return CreateDocumentItem( resourcePath, item, options );
                                break;
                            }
                    }
                }
            }
        }

        ThrowIfNoResourceLocationFor();
        var migrationName = Migration.VersionedName<TMigration>();

        var clusterHelper = await _clusterProvider.GetClusterHelperAsync()
            .ConfigureAwait( false );

        using var tts = TimeoutTokenSource.CreateTokenSource( timeout );
        using var lts = CancellationTokenSource.CreateLinkedTokenSource( tts.Token, cancellationToken );
        var operationCancelToken = lts.Token;

        foreach ( var (keyspace, id, content) in ReadResources( migrationName, resourcePaths ) )
        {
            operationCancelToken.ThrowIfCancellationRequested();
            await UpsertDocumentAsync( clusterHelper, keyspace, id, content ).ConfigureAwait( false );
        }
    }

    internal static KeyspaceRef ParseDocumentPath( string resourcePath )
    {
        var parts = resourcePath.Split( '.', '/' );

        // Four parts are not documented, but they were the only way to reach another scope before
        // three parts worked. The second part is ignored, as it always was.
        if ( parts.Length is < 2 or > 4 )
            throw new ArgumentException( $"Invalid resource path `{resourcePath}`. Path must be in the form 'bucket[/scope]/collection'.", nameof( resourcePath ) );

        return new KeyspaceRef( default, parts[0], parts.Length > 2 ? parts[^2] : DefaultName, parts[^1] );
    }

    // operations

    private async Task UpsertDocumentAsync( ClusterHelper clusterHelper, KeyspaceRef keyspace, string id, string content )
    {
        _logger?.LogInformation( "UPSERT `{id}` TO {bucketName} SCOPE {scopeName} COLLECTION {collectionName}", id, keyspace.BucketName, keyspace.ScopeName, keyspace.CollectionName );

        var bucket = await clusterHelper.Cluster.BucketAsync( keyspace.BucketName ).ConfigureAwait( false );
        var scope = await bucket.ScopeAsync( keyspace.ScopeName ).ConfigureAwait( false );
        var collection = await scope.CollectionAsync( keyspace.CollectionName ).ConfigureAwait( false );
        await collection.UpsertAsync( id, content, x => x.Transcoder( new RawJsonTranscoder() ) ).ConfigureAwait( false );
    }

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
}
