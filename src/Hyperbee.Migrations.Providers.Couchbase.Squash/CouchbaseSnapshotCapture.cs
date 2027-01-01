using System.Diagnostics;
using System.Text.Json.Nodes;
using Couchbase;
using Couchbase.KeyValue;
using Hyperbee.Migrations.Providers.Couchbase.Parsers;
using Hyperbee.Migrations.Providers.Couchbase.Services;

namespace Hyperbee.Migrations.Providers.Couchbase.Squash;

/// <summary>
/// Reads the structure of a Couchbase cluster as the statements that build it: buckets, scopes,
/// collections and indexes, in every bucket. <c>CouchbaseResourceRunner</c> can run them.
/// </summary>
public static class CouchbaseSnapshotCapture
{
    /// <summary>
    /// What a squash cannot build. It is part of the snapshot, so that a range that adds it can be
    /// refused.
    /// </summary>
    internal const string Unsupported = "-- not supported: ";

    private const string DefaultName = "_default";
    private const string SystemScope = "_system";

    /// <param name="cluster">The cluster to read.</param>
    /// <param name="restApi">The management API of the same cluster.</param>
    /// <param name="ignoredBuckets">Buckets that no migration made.</param>
    /// <param name="cancellationToken">Stops the capture.</param>
    public static async Task<IReadOnlyList<string>> CaptureAsync(
        ICluster cluster,
        ICouchbaseRestApiService restApi,
        IReadOnlyCollection<string> ignoredBuckets,
        CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( cluster );
        ArgumentNullException.ThrowIfNull( restApi );

        var statements = new List<string>();
        var scopeStatements = new List<string>();
        var collectionStatements = new List<string>();

        var buckets = await cluster.Buckets.GetAllBucketsAsync().ConfigureAwait( false );
        foreach ( var settings in buckets.Values.Where( x => !ignoredBuckets.Contains( x.Name ) ).OrderBy( x => x.Name, StringComparer.Ordinal ) )
        {
            statements.Add( CouchbaseBucketSettings.ToStatement( settings ) );

            // the management API knows a new bucket before a client can open it
            var scopes = (await restApi.GetScopesAsync( settings.Name, cancellationToken ).ConfigureAwait( false ))["scopes"]!.AsArray()
                .Select( x => (Name: (string) x!["name"], Collections: x["collections"]!.AsArray()) );

            foreach ( var scope in scopes.Where( x => x.Name != SystemScope ).OrderBy( x => x.Name, StringComparer.Ordinal ) )
            {
                if ( scope.Name != DefaultName )
                    scopeStatements.Add( $"CREATE SCOPE `{settings.Name}`.`{scope.Name}`" );

                collectionStatements.AddRange( scope.Collections
                    .Select( x => (Name: (string) x!["name"], MaxTtl: (long?) x["maxTTL"] ?? 0) )
                    .Where( x => scope.Name != DefaultName || x.Name != DefaultName )
                    .OrderBy( x => x.Name, StringComparer.Ordinal )
                    .Select( x => $"CREATE COLLECTION `{settings.Name}`.`{scope.Name}`.`{x.Name}`"
                        + (x.MaxTtl != 0 ? $" WITH {{\"maxTTL\":{x.MaxTtl}}}" : "") ) );
            }
        }

        statements.AddRange( scopeStatements );
        statements.AddRange( collectionStatements );
        statements.AddRange( await CaptureIndexesAsync( cluster, restApi, ignoredBuckets, cancellationToken ).ConfigureAwait( false ) );

        var functions = await cluster.QueryAsync<string>(
            "SELECT RAW IFMISSING(f.identity.`bucket` || '.' || f.identity.`scope` || '.', '') || f.identity.name " +
            "|| ' ' || ENCODE_JSON(f.definition) FROM system:functions f" ).ConfigureAwait( false );
        var unsupported = new List<string>();
        await foreach ( var function in functions.WithCancellation( cancellationToken ).ConfigureAwait( false ) )
            unsupported.Add( $"{Unsupported}function {function}" );

        var searchIndexes = await cluster.SearchIndexes.GetAllIndexesAsync().ConfigureAwait( false );
        unsupported.AddRange( searchIndexes.Select( x => $"{Unsupported}search index {x.Name}" ) );
        statements.AddRange( unsupported.Order( StringComparer.Ordinal ) );

        return statements;
    }

    // The index service builds in the background. An index is read once it is built, or once it
    // stays deferred. Both services can miss indexes for a while after the index service started, so
    // the management API, which has the state, and the query service have to name the same ones.
    private static async Task<IReadOnlyList<string>> CaptureIndexesAsync(
        ICluster cluster, ICouchbaseRestApiService restApi, IReadOnlyCollection<string> ignoredBuckets, CancellationToken cancellationToken )
    {
        const int SettledReads = 3;
        var limit = TimeSpan.FromMinutes( 5 );
        var elapsed = Stopwatch.StartNew();

        IReadOnlyList<string> last = null;
        var same = 0;

        while ( elapsed.Elapsed < limit )
        {
            var status = await restApi.GetIndexStatusAsync( cancellationToken ).ConfigureAwait( false );
            var statements = IndexStatements( status, ignoredBuckets );

            if ( statements != null && !IndexNames( status, ignoredBuckets ).SetEquals( await QueryIndexNamesAsync().ConfigureAwait( false ) ) )
                statements = null;

            same = statements != null && last != null && statements.SequenceEqual( last, StringComparer.Ordinal ) ? same + 1 : 0;
            if ( same == SettledReads )
                return statements;

            last = statements;
            await Task.Delay( TimeSpan.FromSeconds( 1 ), cancellationToken ).ConfigureAwait( false );
        }

        throw new TimeoutException( $"The indexes were not all built, or not yet known to every service, after {limit.TotalMinutes} minutes." );

        async Task<HashSet<string>> QueryIndexNamesAsync()
        {
            var result = await cluster.QueryAsync<string>(
                "SELECT RAW IFMISSING(i.bucket_id, i.keyspace_id) || '/' || IFMISSING(i.scope_id, '_default') || '/' " +
                "|| CASE WHEN i.bucket_id IS MISSING THEN '_default' ELSE i.keyspace_id END || '/' || i.name " +
                "FROM system:indexes i WHERE i.`using` = 'gsi'" ).ConfigureAwait( false );

            var names = new HashSet<string>( StringComparer.Ordinal );
            await foreach ( var name in result.WithCancellation( cancellationToken ).ConfigureAwait( false ) )
            {
                if ( name.Split( '/' ) is [var bucket, var scope, ..] && scope != SystemScope && !ignoredBuckets.Contains( bucket ) )
                    names.Add( name );
            }

            return names;
        }
    }

    /// <summary>The indexes in the answer of <c>/indexStatus</c>, as <c>bucket/scope/collection/index</c>.</summary>
    internal static HashSet<string> IndexNames( JsonNode status, IReadOnlyCollection<string> ignoredBuckets ) =>
        (status?["indexes"]?.AsArray() ?? [])
            .Where( x => (string) x!["scope"] != SystemScope && !ignoredBuckets.Contains( (string) x["bucket"] ) )
            .Select( x => $"{x["bucket"]}/{x["scope"] ?? DefaultName}/{x["collection"] ?? DefaultName}/{x["indexName"] ?? x["index"]}" )
            .ToHashSet( StringComparer.Ordinal );

    /// <summary>
    /// The statements for the answer of <c>/indexStatus</c>, or null while an index is still being
    /// built. An index that was created deferred and built later needs both statements.
    /// </summary>
    internal static IReadOnlyList<string> IndexStatements( JsonNode status, IReadOnlyCollection<string> ignoredBuckets )
    {
        var indexes = (status?["indexes"]?.AsArray() ?? [])
            .Where( x => (string) x!["scope"] != SystemScope && !ignoredBuckets.Contains( (string) x["bucket"] ) )
            .Select( x => (
                Keyspace: Keyspace( (string) x["bucket"], (string) x["scope"], (string) x["collection"] ),
                Name: (string) (x["indexName"] ?? x["index"]),
                Definition: ((string) x["definition"])!.Trim(),
                Status: (string) x["status"]) )
            .Distinct() // one entry for each replica
            .OrderBy( x => x.Keyspace, StringComparer.Ordinal )
            .ThenBy( x => x.Name, StringComparer.Ordinal )
            .ToArray();

        if ( indexes.Any( x => x.Status is not ("Ready" or "Created") ) )
            return null;

        return
        [
            .. indexes.Select( x => x.Definition ),
            .. indexes
                .Where( x => x.Status == "Ready" && x.Definition.Contains( "\"defer_build\":true", StringComparison.Ordinal ) )
                .Select( x => $"BUILD INDEX ON {x.Keyspace}(`{x.Name}`)" )
        ];
    }

    private static string Keyspace( string bucket, string scope, string collection ) =>
        scope is null or DefaultName && collection is null or DefaultName
            ? $"`{bucket}`"
            : $"`{bucket}`.`{scope}`.`{collection}`";
}
