#nullable enable
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenSearch.Client;
using OpenSearch.Net;
using HttpMethod = OpenSearch.Net.HttpMethod;

namespace Hyperbee.Migrations.Providers.OpenSearch.Squash;

/// <summary>
/// Reads the structure of a cluster as statements that <c>OpenSearchResourceRunner</c> can run.
/// </summary>
/// <remarks>
/// The order is the order in which a new cluster runs them. Indices come before index templates and
/// policies, because an index is read with the settings, mappings and aliases that it got from its
/// templates, and has to come back without getting them a second time.
/// </remarks>
public static class OpenSearchSnapshotCapture
{
    /// <summary>Starts an entry for something that has no statement. A squash that adds one is refused.</summary>
    internal const string Unsupported = "-- not supported: ";

    // Indices that the server and its plugins create for themselves, some of them long after the start.
    private static readonly string[] SystemIndices =
        [".opendistro", ".opensearch", ".plugins", ".ql-", ".tasks", ".kibana", ".geospatial", "top_queries-", "security-auditlog-"];

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <param name="client">A client for the cluster.</param>
    /// <param name="ismPathPrefix">
    /// <see cref="OpenSearchTopologySignature.IsmPathPrefix"/>, or empty when the cluster has no
    /// Index State Management.
    /// </param>
    /// <param name="cancellationToken">Stops the reads.</param>
    public static async Task<IReadOnlyList<string>> CaptureAsync(
        IOpenSearchClient client,
        string ismPathPrefix,
        CancellationToken cancellationToken = default )
    {
        if ( client == null )
            throw new ArgumentNullException( nameof( client ) );

        cancellationToken.ThrowIfCancellationRequested();

        var ll = client.LowLevel;
        Task<JsonObject> Get( string path, string? name = null, object? value = null ) => GetAsync( ll, path, name, value, cancellationToken );

        var indices = await Get( "_all", "expand_wildcards", "all" ).ConfigureAwait( false );
        var policies = string.IsNullOrWhiteSpace( ismPathPrefix )
            ? []
            : Items( await Get( $"{ismPathPrefix}/policies", "size", MaxPolicies ).ConfigureAwait( false ), "policies" );

        if ( policies.Count >= MaxPolicies )
            throw new MigrationException( $"The cluster has {MaxPolicies} or more ISM policies, more than a snapshot can read." );

        var statements = new List<string>();

        statements.AddRange( PipelineStatements( await Get( "_ingest/pipeline" ).ConfigureAwait( false ) ) );
        statements.AddRange( IndexStatements( indices ) );
        statements.AddRange( Named( await Get( "_component_template" ).ConfigureAwait( false ), "component_templates", "component_template", "CREATE COMPONENT" ) );
        statements.AddRange( Named( await Get( "_index_template" ).ConfigureAwait( false ), "index_templates", "index_template", "CREATE TEMPLATE" ) );
        statements.AddRange( policies.Select( PolicyStatement ).OrderBy( x => x, StringComparer.Ordinal ) );

        if ( policies.Count > 0 )
            statements.AddRange( AttachmentStatements( await ReadAttachmentsAsync( ll, ismPathPrefix, indices, policies, cancellationToken ).ConfigureAwait( false ) ) );

        statements.AddRange( UnsupportedEntries(
            legacyTemplates: await Get( "_template" ).ConfigureAwait( false ),
            dataStreams: await Get( "_data_stream" ).ConfigureAwait( false ),
            searchPipelines: await Get( "_search/pipeline" ).ConfigureAwait( false ),
            scripts: await Get( "_cluster/state/metadata", "filter_path", "metadata.stored_scripts" ).ConfigureAwait( false ),
            settings: await Get( "_cluster/settings", "flat_settings", true ).ConfigureAwait( false ) ) );

        return statements;
    }

    private const int MaxPolicies = 1000;

    // ---- statements ------------------------------------------------------------

    internal static IEnumerable<string> PipelineStatements( JsonObject pipelines ) => pipelines
        .OrderBy( x => x.Key, StringComparer.Ordinal )
        .Select( x => Statement( "CREATE PIPELINE", x.Key, x.Value ) );

    /// <summary>The statements for the answer of <c>GET /_all</c>.</summary>
    internal static IEnumerable<string> IndexStatements( JsonObject indices )
    {
        var aliasStatements = new List<string>();
        var unsupported = new List<string>();

        foreach ( var (name, value) in indices.OrderBy( x => x.Key, StringComparer.Ordinal ) )
        {
            // the indices behind a data stream belong to the data stream
            if ( IsSystemIndex( name ) || name.StartsWith( ".ds-", StringComparison.Ordinal ) )
                continue;

            var index = Clone( value );
            var settings = (index["settings"]?["index"] as JsonObject) ?? [];

            if ( settings.ContainsKey( "verified_before_close" ) )
            {
                unsupported.Add( $"{Unsupported}closed index {name}" );
                continue;
            }

            // what the server decides for each index
            foreach ( var key in new[] { "creation_date", "uuid", "version", "provided_name", "resize" } )
                settings.Remove( key );
            if ( settings["routing"]?["allocation"] is JsonObject allocation )
                allocation.Remove( "initial_recovery" );

            // CREATE INDEX makes a mapping strict when it does not say what it is
            if ( index["mappings"] is not JsonObject mappings )
                index["mappings"] = mappings = [];
            if ( !mappings.ContainsKey( "dynamic" ) )
                mappings["dynamic"] = "true";

            // A plain alias gets its own statement, so that a range can add one to an earlier index.
            // ALIAS ADD has no form for a filter, routing or a write index.
            if ( index["aliases"] is JsonObject aliases )
            {
                foreach ( var alias in aliases.Where( x => x.Value is JsonObject { Count: 0 } ).Select( x => x.Key ).OrderBy( x => x, StringComparer.Ordinal ).ToArray() )
                {
                    aliasStatements.Add( $"ALIAS ADD `{alias}` ON `{name}`" );
                    aliases.Remove( alias );
                }

                if ( aliases.Count == 0 )
                    index.Remove( "aliases" );
            }

            yield return Statement( "CREATE INDEX", name, index );
        }

        foreach ( var statement in aliasStatements.Concat( unsupported ) )
            yield return statement;
    }

    /// <summary>The statements for a list of <c>{ "name": ..., "[key]": { ... } }</c>.</summary>
    internal static IEnumerable<string> Named( JsonObject response, string list, string key, string verb ) => Items( response, list )
        .OrderBy( x => (string) x["name"]!, StringComparer.Ordinal )
        .Select( x => Statement( verb, (string) x["name"]!, x[key] ) );

    internal static string PolicyStatement( JsonObject entry )
    {
        var policy = Clone( entry["policy"] );

        foreach ( var key in new[] { "policy_id", "last_updated_time", "schema_version", "user" } )
            policy.Remove( key );
        foreach ( var key in new[] { "error_notification", "ism_template" }.Where( x => policy[x] is null ) )
            policy.Remove( key );
        foreach ( var template in Items( policy, "ism_template" ) )
            template.Remove( "last_updated_time" );

        return Statement( "CREATE POLICY", (string) entry["_id"]!, new JsonObject { ["policy"] = policy } );
    }

    private static IEnumerable<string> AttachmentStatements( IReadOnlyDictionary<string, string> attachments ) => attachments
        .OrderBy( x => x.Key, StringComparer.Ordinal )
        .Select( x => $"APPLY POLICY `{x.Value}` TO `{x.Key}`" );

    internal static IEnumerable<string> UnsupportedEntries(
        JsonObject legacyTemplates, JsonObject dataStreams, JsonObject searchPipelines, JsonObject scripts, JsonObject settings )
    {
        var entries = legacyTemplates.Select( x => $"legacy template {x.Key} {Compact( x.Value )}" )
            .Concat( Items( dataStreams, "data_streams" ).Select( x => $"data stream {x["name"]}" ) )
            .Concat( searchPipelines.Select( x => $"search pipeline {x.Key} {Compact( x.Value )}" ) )
            .Concat( ((scripts["metadata"]?["stored_scripts"] as JsonObject) ?? []).Select( x => $"stored script {x.Key} {Compact( x.Value )}" ) )
            // the ISM and machine learning plugins write settings of their own
            .Concat( ((settings["persistent"] as JsonObject) ?? [])
                .Where( x => !x.Key.StartsWith( "plugins.", StringComparison.Ordinal ) )
                .Select( x => $"cluster setting {x.Key} {Compact( x.Value )}" ) );

        return entries.OrderBy( x => x, StringComparer.Ordinal ).Select( x => Unsupported + x );
    }

    private static string Statement( string verb, string name, JsonNode? body ) =>
        $"{verb} `{name}` WITH BODY {Sorted( body )!.ToJsonString( Indented ).Replace( "\r\n", "\n" )}";

    private static string Compact( JsonNode? value ) => Sorted( value )?.ToJsonString() ?? "null";

    // The order of the fields has no meaning to the server, and it does not always return the same one.
    private static JsonNode? Sorted( JsonNode? node )
    {
        switch ( node )
        {
            case JsonObject source:
                var result = new JsonObject();
                foreach ( var (key, value) in source.OrderBy( x => x.Key, StringComparer.Ordinal ) )
                    result[key] = Sorted( value );
                return result;

            case JsonArray array:
                return new JsonArray( array.Select( Sorted ).ToArray() );

            default:
                return node?.DeepClone();
        }
    }

    // ---- ISM attachments ---------------------------------------------------------

    // The server attaches a policy to a new index that matches the policy's ism_template a moment
    // after it creates the index, so a read waits for the ones that are due.
    private static async Task<IReadOnlyDictionary<string, string>> ReadAttachmentsAsync(
        IOpenSearchLowLevelClient ll,
        string ismPathPrefix,
        JsonObject indices,
        IReadOnlyList<JsonObject> policies,
        CancellationToken cancellationToken )
    {
        var due = DueAttachments( indices, policies );
        var waiting = Stopwatch.StartNew();

        while ( true )
        {
            // an attachment is a document, which a search finds only after a refresh
            await SendAsync( ll, HttpMethod.POST, ".opendistro-ism-config/_refresh", null, null, cancellationToken ).ConfigureAwait( false );
            var explained = await GetAsync( ll, $"{ismPathPrefix}/explain/*", null, null, cancellationToken ).ConfigureAwait( false );

            var attachments = explained
                .Where( x => x.Value is JsonObject && !IsSystemIndex( x.Key ) )
                .Select( x => (x.Key, Policy: (string?) (x.Value!["policy_id"] ?? x.Value["index.plugins.index_state_management.policy_id"] ?? x.Value["index.opendistro.index_state_management.policy_id"])) )
                .Where( x => x.Policy != null )
                .ToDictionary( x => x.Key, x => x.Policy!, StringComparer.Ordinal );

            // a policy that was detached again never arrives
            if ( due.All( attachments.ContainsKey ) || waiting.Elapsed > TimeSpan.FromSeconds( 30 ) )
                return attachments;

            await Task.Delay( TimeSpan.FromMilliseconds( 500 ), cancellationToken ).ConfigureAwait( false );
        }
    }

    /// <summary>The indices that are newer than an <c>ism_template</c> that matches them.</summary>
    internal static IReadOnlyList<string> DueAttachments( JsonObject indices, IReadOnlyList<JsonObject> policies )
    {
        var templates = policies
            .SelectMany( x => Items( (JsonObject) x["policy"]!, "ism_template" ) )
            .SelectMany( x => (x["index_patterns"] as JsonArray ?? [])
                .Select( pattern => (
                    Pattern: new Regex( "^" + Regex.Escape( (string) pattern! ).Replace( "\\*", ".*" ) + "$" ),
                    Since: (long) x["last_updated_time"]!) ) )
            .ToArray();

        return indices
            .Where( x => !x.Key.StartsWith( '.' ) )
            .Where( x => (string?) x.Value!["settings"]?["index"]?["hidden"] != "true" )
            .Where( x => templates.Any( t => t.Pattern.IsMatch( x.Key )
                && long.Parse( (string) x.Value!["settings"]!["index"]!["creation_date"]! ) > t.Since ) )
            .Select( x => x.Key )
            .ToArray();
    }

    // ---- helpers -------------------------------------------------------------------

    private static bool IsSystemIndex( string name ) =>
        SystemIndices.Any( prefix => name.StartsWith( prefix, StringComparison.Ordinal ) );

    private static IReadOnlyList<JsonObject> Items( JsonObject response, string list ) =>
        (response[list] as JsonArray ?? []).Select( x => (JsonObject) x! ).ToArray();

    private static JsonObject Clone( JsonNode? node ) => (JsonObject) node!.DeepClone();

    private static async Task<JsonObject> GetAsync(
        IOpenSearchLowLevelClient ll, string path, string? name, object? value, CancellationToken cancellationToken )
    {
        var body = await SendAsync( ll, HttpMethod.GET, path, name, value, cancellationToken ).ConfigureAwait( false );
        return string.IsNullOrWhiteSpace( body ) ? [] : (JsonObject) JsonNode.Parse( body )!;
    }

    // 404 means that there are none, or that the cluster does not have the feature.
    private static async Task<string?> SendAsync(
        IOpenSearchLowLevelClient ll, HttpMethod method, string path, string? name, object? value, CancellationToken cancellationToken )
    {
        StringResponse response;
        try
        {
            response = await ll.DoRequestAsync<StringResponse>(
                method, path, cancellationToken,
                requestParameters: name == null ? null : new Query( method, name, value! ) ).ConfigureAwait( false );
        }
        catch ( OpenSearchClientException ex ) when ( ex.Response?.HttpStatusCode == 404 )
        {
            return null;
        }

        if ( response.HttpStatusCode == 404 )
            return null;

        if ( !response.Success )
            throw new MigrationException(
                $"OpenSearch snapshot capture: {method} `{path}` failed with HTTP {response.HttpStatusCode}. " +
                (response.OriginalException?.Message ?? response.Body) );

        return response.Body;
    }

    private sealed class Query : RequestParameters<Query>
    {
        public override HttpMethod DefaultHttpMethod { get; }
        public override bool SupportsBody => false;

        public Query( HttpMethod method, string name, object value )
        {
            DefaultHttpMethod = method;
            QueryString[name] = value;
        }
    }
}
