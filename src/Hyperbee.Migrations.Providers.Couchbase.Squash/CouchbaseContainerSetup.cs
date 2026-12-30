using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;
using Testcontainers.Couchbase;

namespace Hyperbee.Migrations.Providers.Couchbase.Squash;

/// <summary>
/// Post-start configuration helpers for a Testcontainers <see cref="CouchbaseContainer"/>.
/// The library's default startup callback (registered in CouchbaseBuilder.Init)
/// fully provisions the cluster: enables kv/index/n1ql/fts services, sets
/// alternate ("external") addresses on the host-mapped ports, creates the
/// default bucket, and locks Administrator credentials. Two extra steps are
/// still required for squash codegen + ledger-bootstrap flows:
/// <list type="bullet">
///   <item>GSI indexer storage mode (<c>forestdb</c> on Community Edition).
///         Required before any <c>CREATE INDEX</c> call. Without this the
///         SDK's <c>CreatePrimaryIndexAsync</c> throws
///         <c>InternalServerFailureException 5000</c>
///         "Please Set Indexer Storage Mode Before Create Index".</item>
///   <item>Cluster data-service RAM quota bumped above the library
///         default (<c>Data.MinimumQuotaMb</c> = 256 MB), so the test
///         buckets fit with headroom. We POST <c>memoryQuota=1024</c>
///         to <c>/pools/default</c>.</item>
/// </list>
/// These cannot be wired via <c>WithStartupCallback</c> because that
/// REPLACES (not appends to) the library's default callback; calling it
/// would skip <c>setupServices</c>/credentials/default-bucket. Instead
/// callers invoke <see cref="PostStartConfigureAsync"/> after
/// <c>container.StartAsync</c> returns.
/// </summary>
public static class CouchbaseContainerSetup
{
    private static readonly TimeSpan IndexServiceTimeout = TimeSpan.FromMinutes( 3 );

    /// <summary>
    /// Apply the post-start tweaks the library default callback skips
    /// (memory quota bump + indexer storage mode). Run AFTER
    /// <c>container.StartAsync</c> returns; the library default has
    /// already provisioned services + credentials by then.
    /// </summary>
    public static async Task PostStartConfigureAsync(
        DotNet.Testcontainers.Containers.IContainer container,
        int mgmtPort,
        int memoryQuotaMb = 1024,
        CancellationToken cancellationToken = default )
    {
        await ConfigureClusterMemoryAsync( container, mgmtPort, memoryQuotaMb, cancellationToken ).ConfigureAwait( false );
        await WaitForFirstRebalanceAsync( container, cancellationToken ).ConfigureAwait( false );
        await ConfigureIndexerStorageModeAsync( container, mgmtPort, cancellationToken ).ConfigureAwait( false );
        await WaitForIndexServiceAsync( container, mgmtPort, cancellationToken ).ConfigureAwait( false );
    }

    // About 15 seconds after it starts, the index service of a new node runs a rebalance that takes
    // a moment. Setting the storage mode restarts the service. When that happens during the
    // rebalance, the service comes back with the rebalance marked as running, never clears it, and
    // refuses every CREATE INDEX. Only the log of the service shows that the rebalance is over.
    private static async Task WaitForFirstRebalanceAsync(
        DotNet.Testcontainers.Containers.IContainer container, CancellationToken cancellationToken )
    {
        const string Finished = "grep -q 'cleanupRebalanceRunning Cleanup' /opt/couchbase/var/lib/couchbase/logs/indexer.log";

        var elapsed = Stopwatch.StartNew();
        while ( elapsed.Elapsed < TimeSpan.FromMinutes( 1 ) )
        {
            var result = await container.ExecAsync( ["sh", "-c", Finished], cancellationToken ).ConfigureAwait( false );
            if ( result.ExitCode == 0 )
                return;

            await Task.Delay( TimeSpan.FromSeconds( 1 ), cancellationToken ).ConfigureAwait( false );
        }

        // Another image may log it differently. WaitForIndexServiceAsync still finds a service that
        // is not usable.
    }

    // An index on the bucket that the container brings proves that the index service is usable.
    private static async Task WaitForIndexServiceAsync(
        DotNet.Testcontainers.Containers.IContainer container, int mgmtPort, CancellationToken cancellationToken )
    {
        using var http = BuildClient( container, mgmtPort );
        var query = new Uri( $"http://{container.Hostname}:{container.GetMappedPublicPort( CouchbaseBuilder.QueryPort )}/query/service" );

        var buckets = await http.GetFromJsonAsync<JsonArray>( "/pools/default/buckets", cancellationToken ).ConfigureAwait( false );
        var bucket = (string) buckets?.FirstOrDefault()?["name"];
        if ( bucket == null )
            return;

        const string Index = "hyperbee_ready";
        string last;
        var elapsed = Stopwatch.StartNew();
        do
        {
            last = await QueryAsync( $"CREATE PRIMARY INDEX `{Index}` ON `{bucket}`" ).ConfigureAwait( false );
            if ( last == null || last.Contains( "already exists", StringComparison.OrdinalIgnoreCase ) )
            {
                while ( await QueryAsync( $"DROP INDEX `{Index}` ON `{bucket}`" ).ConfigureAwait( false ) is { } error
                    && !error.Contains( "not found", StringComparison.OrdinalIgnoreCase )
                    && elapsed.Elapsed < IndexServiceTimeout )
                {
                    await Task.Delay( TimeSpan.FromSeconds( 1 ), cancellationToken ).ConfigureAwait( false );
                }
                return;
            }

            await Task.Delay( TimeSpan.FromSeconds( 2 ), cancellationToken ).ConfigureAwait( false );
        } while ( elapsed.Elapsed < IndexServiceTimeout );

        throw new InvalidOperationException( $"The Couchbase index service was not ready after {IndexServiceTimeout}. Last answer: {last}" );

        // null when it worked, otherwise the answer
        async Task<string> QueryAsync( string statement )
        {
            try
            {
                using var response = await http
                    .PostAsync( query, new FormUrlEncodedContent( [new( "statement", statement )] ), cancellationToken )
                    .ConfigureAwait( false );
                return response.IsSuccessStatusCode
                    ? null
                    : await response.Content.ReadAsStringAsync( cancellationToken ).ConfigureAwait( false );
            }
            catch ( HttpRequestException ex )
            {
                return ex.Message;
            }
        }
    }

    private static async Task ConfigureClusterMemoryAsync(
        DotNet.Testcontainers.Containers.IContainer container, int mgmtPort, int memoryQuotaMb, CancellationToken cancellationToken )
    {
        using var http = BuildClient( container, mgmtPort );

        const int maxAttempts = 30;
        for ( var attempt = 1; ; attempt++ )
        {
            var form = new FormUrlEncodedContent( new[]
            {
                new KeyValuePair<string, string>( "memoryQuota", memoryQuotaMb.ToString( System.Globalization.CultureInfo.InvariantCulture ) )
            } );
            using var request = new HttpRequestMessage( HttpMethod.Post, "/pools/default" ) { Content = form };
            try
            {
                using var response = await http.SendAsync( request, cancellationToken ).ConfigureAwait( false );
                if ( response.IsSuccessStatusCode )
                    return;

                if ( attempt >= maxAttempts )
                {
                    var body = await response.Content.ReadAsStringAsync( cancellationToken ).ConfigureAwait( false );
                    throw new InvalidOperationException(
                        $"POST /pools/default (memoryQuota={memoryQuotaMb}) failed after {maxAttempts} attempts: HTTP {(int) response.StatusCode}. Body: {body}" );
                }
            }
            catch ( HttpRequestException ) when ( attempt < maxAttempts )
            {
                // transient
            }
            await Task.Delay( TimeSpan.FromMilliseconds( 500 ), cancellationToken ).ConfigureAwait( false );
        }
    }

    private static async Task ConfigureIndexerStorageModeAsync(
        DotNet.Testcontainers.Containers.IContainer container, int mgmtPort, CancellationToken cancellationToken )
    {
        using var http = BuildClient( container, mgmtPort );

        const int maxAttempts = 30;
        for ( var attempt = 1; ; attempt++ )
        {
            var form = new FormUrlEncodedContent( new[]
            {
                new KeyValuePair<string, string>( "storageMode", "forestdb" ),
                new KeyValuePair<string, string>( "logLevel", "info" )
            } );
            using var request = new HttpRequestMessage( HttpMethod.Post, "/settings/indexes" ) { Content = form };
            try
            {
                using var response = await http.SendAsync( request, cancellationToken ).ConfigureAwait( false );
                if ( response.IsSuccessStatusCode )
                    return;

                if ( attempt >= maxAttempts )
                {
                    var body = await response.Content.ReadAsStringAsync( cancellationToken ).ConfigureAwait( false );
                    throw new InvalidOperationException(
                        $"POST /settings/indexes failed after {maxAttempts} attempts: HTTP {(int) response.StatusCode}. Body: {body}" );
                }
            }
            catch ( HttpRequestException ) when ( attempt < maxAttempts )
            {
                // transient
            }
            await Task.Delay( TimeSpan.FromMilliseconds( 500 ), cancellationToken ).ConfigureAwait( false );
        }
    }

    private static HttpClient BuildClient(
        DotNet.Testcontainers.Containers.IContainer container, int mgmtPort )
    {
        var http = new HttpClient
        {
            BaseAddress = new Uri( $"http://{container.Hostname}:{mgmtPort}" )
        };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String( Encoding.ASCII.GetBytes(
                $"{CouchbaseBuilder.DefaultUsername}:{CouchbaseBuilder.DefaultPassword}" ) ) );
        return http;
    }
}
