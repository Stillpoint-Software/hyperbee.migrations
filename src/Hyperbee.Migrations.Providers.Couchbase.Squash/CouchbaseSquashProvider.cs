using Couchbase;
using Couchbase.Query;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Hyperbee.Migrations.Providers.Couchbase.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Hyperbee.Migrations.Providers.Couchbase.Squash;

/// <summary>
/// Couchbase implementation of <see cref="ISquashProvider"/>. Discovered
/// by the CLI via the migration assembly's reference closure (per ADR-0024).
/// </summary>
public sealed class CouchbaseSquashProvider : ISquashProvider
{
    private readonly IEphemeralProvisioner _provisioner;

    public string ProviderId => "couchbase";
    public string SquashFileExtension => ".pql";

    public CouchbaseSquashProvider()
        : this( provisioner: null )
    {
    }

    public CouchbaseSquashProvider( IEphemeralProvisioner provisioner )
    {
        _provisioner = provisioner ?? new CouchbaseEphemeralProvisioner();
    }

    public async Task<SquashGenerationResult> GenerateAsync(
        SquashRequest context,
        CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( context );

        // Provider option: target bucket. The squash records its settings on the live cluster;
        // the snapshot itself covers every bucket.
        var bucketName = context.ProviderOptions != null
            && context.ProviderOptions.TryGetValue( "bucket-name", out var bn )
            && !string.IsNullOrWhiteSpace( bn )
            ? bn
            : throw new InvalidOperationException(
                "Couchbase squash codegen requires the target bucket name. Supply " +
                "--provider-option bucket-name=<name>." );

        var capture = new CouchbaseEphemeralCapture(
            applyMigrations: async ( connStr, upTo, hints, ct ) =>
                await ApplyMigrationsViaHostAsync(
                    context.MigrationHost,
                    connStr,
                    upTo,
                    hints,
                    ct ).ConfigureAwait( false ),
            provisioner: _provisioner );

        var liveOptions = LiveClusterOptions( context.ConnectionString, context.ProviderOptions );
        var liveCluster = await Cluster.ConnectAsync( liveOptions ).ConfigureAwait( false );
        try
        {
            await liveCluster.WaitUntilReadyAsync( TimeSpan.FromMinutes( 1 ) ).ConfigureAwait( false );

            // CouchbaseRestApiService talks to /pools/default/... via REST.
            // Couchbase REST endpoints require basic auth even when the SDK
            // already has cluster credentials. Wire the auth header explicitly.
            var (username, password) = Credentials( context.ProviderOptions );
            using var http = new HttpClient();
            http.DefaultRequestHeaders.Authorization =
                new System.Net.Http.Headers.AuthenticationHeaderValue(
                    "Basic",
                    Convert.ToBase64String( System.Text.Encoding.ASCII.GetBytes( $"{username}:{password}" ) ) );
            var liveRestApi = new CouchbaseRestApiService(
                http,
                new OptionsWrapper<ClusterOptions>( liveOptions ),
                NullLogger<CouchbaseRestApiService>.Instance );

            var ctx = new CouchbaseSquashGenerationContext(
                squashName: context.SquashName,
                squashVersion: context.ToVersion,
                cluster: liveCluster,
                restApi: liveRestApi,
                bucketName: bucketName,
                captureSnapshotAsync: ( req, ct ) => capture.CaptureAsync( req, ct ) );

            var result = await new HybridStrategy()
                .GenerateAsync( ctx, context.Descriptors, context.Options, cancellationToken )
                .ConfigureAwait( false );

            if ( result is not SquashGenerationResult.Generated generated || context.Options?.SkipVerifyForTestingOnly == true )
                return result;

            // The verifier runs the original migrations again, so a migration that builds something
            // different each time is caught too.
            var verifier = new CouchbaseSquashVerifier { CaptureFromGeneratedAsync = capture.CaptureFromGeneratedAsync };
            var verification = await verifier.VerifyAsync( ctx, generated, cancellationToken ).ConfigureAwait( false );

            return verification is VerificationResult.Failed failed
                ? new SquashGenerationResult.Failed( $"{failed.Detail}\n{failed.DiffSummary}".TrimEnd(), failed.Cause )
                : generated;
        }
        finally
        {
            await liveCluster.DisposeAsync().ConfigureAwait( false );
        }
    }

    public IReadOnlyList<MigrationSourceVerdict> ScanSource( string sourceDirectory )
    {
        if ( string.IsNullOrWhiteSpace( sourceDirectory ) )
            return Array.Empty<MigrationSourceVerdict>();

        var verdicts = CouchbaseMigrationSourceScanner.Scan( sourceDirectory );
        return verdicts
            .Select( v => new MigrationSourceVerdict
            {
                FilePath = v.FilePath,
                ClassName = v.ClassName,
                RequiresAnnotation = v.RequiresAnnotation,
                DataOpHits = v.DataOpHits,
                NonDeterminismHits = v.NonDeterminismHits
            } )
            .ToArray();
    }

    public async Task<long> ProbeLastAppliedVersionAsync(
        string liveConnectionString,
        IReadOnlyDictionary<string, string> providerOptions,
        CancellationToken cancellationToken )
    {
        // RB-3: read bucket/scope/collection from per-environment overrides.
        var bucketName = providerOptions != null
            && providerOptions.TryGetValue( "bucket-name", out var bn )
            && !string.IsNullOrWhiteSpace( bn )
            ? bn
            : throw new InvalidOperationException(
                "Couchbase fleet probe requires the target bucket name. Supply " +
                "`bucket-name` in the fleet manifest topology overrides." );
        var defaults = new CouchbaseMigrationOptions();
        var scopeName = Option( providerOptions, "scope-name" ) ?? defaults.ScopeName;
        var collectionName = Option( providerOptions, "collection-name" ) ?? defaults.CollectionName;

        var cluster = await Cluster.ConnectAsync( LiveClusterOptions( liveConnectionString, providerOptions ) ).ConfigureAwait( false );
        try
        {
            await cluster.WaitUntilReadyAsync( TimeSpan.FromMinutes( 1 ) ).ConfigureAwait( false );

            // No ledger means that nothing is applied. Any other failure has to stop the squash.
            if ( !await cluster.Helper().CollectionExistsAsync( bucketName, scopeName, collectionName ).ConfigureAwait( false ) )
                return 0;

            var result = await cluster.QueryAsync<string>(
                $"SELECT RAW META(d).id FROM `{bucketName}`.`{scopeName}`.`{collectionName}` d",
                new QueryOptions().ScanConsistency( QueryScanConsistency.RequestPlus ).CancellationToken( cancellationToken ) )
                .ConfigureAwait( false );

            // record.<version>.<name>
            var highest = 0L;
            await foreach ( var id in result.WithCancellation( cancellationToken ).ConfigureAwait( false ) )
            {
                var parts = id.Split( '.' );
                if ( parts.Length > 2 && parts[0] == "record" && long.TryParse( parts[1], out var version ) )
                    highest = Math.Max( highest, version );
            }

            return highest;
        }
        finally
        {
            await cluster.DisposeAsync().ConfigureAwait( false );
        }
    }

    private static string Option( IReadOnlyDictionary<string, string> options, string name ) =>
        options != null && options.TryGetValue( name, out var value ) && !string.IsNullOrWhiteSpace( value ) ? value : null;

    // The defaults are those of a Testcontainers.Couchbase cluster.
    private static (string Username, string Password) Credentials( IReadOnlyDictionary<string, string> options ) =>
        (Option( options, "username" ) ?? "Administrator", Option( options, "password" ) ?? "password");

    private static ClusterOptions LiveClusterOptions( string connectionString, IReadOnlyDictionary<string, string> options )
    {
        var (username, password) = Credentials( options );
        var clusterOptions = new ClusterOptions { ConnectionString = connectionString }.WithPasswordAuthentication( username, password );

        // The connection string has the KV port. The management port is needed too when it is not
        // the default, as with mapped container ports.
        if ( int.TryParse( Option( options, "mgmt-port" ), out var mgmtPort ) )
            clusterOptions.BootstrapHttpPort = mgmtPort;

        return clusterOptions;
    }

    private static async Task ApplyMigrationsViaHostAsync(
        IMigrationHost host,
        string connectionString,
        long upToVersion,
        IReadOnlyDictionary<string, string> providerHints,
        CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( host );

        var ctx = new MigrationHostContext( connectionString )
        {
            ProviderHints = providerHints
        };

        var serviceProvider = await host.ConfigureAsync( ctx, cancellationToken ).ConfigureAwait( false );
        try
        {
            SquashSnapshot.StopAt( serviceProvider.GetRequiredService<CouchbaseMigrationOptions>(), upToVersion );
            await serviceProvider.GetRequiredService<CouchbaseMigrationRunner>().RunAsync( cancellationToken ).ConfigureAwait( false );
        }
        finally
        {
            if ( serviceProvider is IAsyncDisposable iad ) await iad.DisposeAsync().ConfigureAwait( false );
            else if ( serviceProvider is IDisposable d ) d.Dispose();
        }
    }
}
