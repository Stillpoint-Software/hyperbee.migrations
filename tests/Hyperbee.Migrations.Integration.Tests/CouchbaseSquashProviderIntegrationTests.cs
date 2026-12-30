//#define INTEGRATIONS
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json.Nodes;
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Integration.Tests.Container.Couchbase;
using Hyperbee.Migrations.Providers.Couchbase;
using Hyperbee.Migrations.Providers.Couchbase.Resources;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Hyperbee.Migrations.Providers.Couchbase.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// End-to-end coverage for CouchbaseSquashProvider per ADR-0024 Week 2.
// Uses an isolated Couchbase container for the live probe so it doesn't
// conflict with the shared CouchbaseTestContainer + CouchbaseRunnerTest.
//
// F-1 closed: IsolatedCouchbaseContainer configures
// setupAlternateAddresses so host-side SDK connections work cleanly.

[TestClass]
[DoNotParallelize]
// LocalOnly: heavy container-based integration test; excluded from the gating CI matrix (does not gate the NuGet publish). Runs locally / on demand.
[TestCategory( "LocalOnly" )]
public class CouchbaseSquashProviderIntegrationTests
{
    // Other tests discover every migration in this assembly that has no profile.
    private const string Profile = "couchbase-squash";

    private static Assembly _sampleAssembly;
    private static IsolatedCouchbaseContainer _liveProbeContainer;

    [ClassInitialize( InheritanceBehavior.None )]
    public static async Task ClassSetup( TestContext context )
    {
        _sampleAssembly = LoadSampleAssembly();
        _liveProbeContainer = await IsolatedCouchbaseContainer.StartAsync();
    }

    [ClassCleanup( InheritanceBehavior.None )]
    public static async Task ClassCleanup()
    {
        if ( _liveProbeContainer != null )
            await _liveProbeContainer.DisposeAsync();
    }

    // Generates a squash, deletes the originals, and runs what is left on an empty cluster. The
    // result has to match a cluster that ran the originals.
    [TestMethod]
    [DataRow( 1000L, 2000L )]
    [DataRow( 2000L, 2000L )]
    public async Task Squash_OfTheSample_BuildsTheSameStructure( long from, long to )
    {
        var types = DescribeSampleMigrations( _sampleAssembly )
            .Where( d => d.Attribute.Version <= to )
            .Select( d => d.Type )
            .ToArray();

        StringAssert.Contains( await AssertBuildsTheSameStructureAsync( types, from, to ), "idx_users_email" );
    }

    [TestMethod]
    [DataRow( 10L, 20L )]
    [DataRow( 20L, 20L )]
    public async Task Squash_OfScopesCollectionsAndIndexes_BuildsTheSameStructure( long from, long to ) =>
        await AssertBuildsTheSameStructureAsync( [typeof( CouchBase ), typeof( CouchFeatures )], from, to );

    [TestMethod]
    public async Task Squash_RangeThatDropsAnEarlierIndex_IsRefused()
    {
        var result = await GenerateAsync( new Host( [typeof( CouchBase ), typeof( CouchDropsBase )] ), 30, 30 );

        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "Start the range" );
    }

    [TestMethod]
    public async Task Squash_OfAQueryFunction_IsRefused()
    {
        var result = await GenerateAsync( new Host( [typeof( CouchFunction )] ), 35, 35 );

        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "function plus_one" );
    }

    // A migration that builds something different each time cannot be squashed. Only running the
    // generated script can show that, so this fails if the check is ever left out.
    [TestMethod]
    public async Task Squash_ThatBuildsSomethingElse_IsRefused()
    {
        var result = await GenerateAsync( new Host( [typeof( CouchUnrepeatable )] ), 40, 40 );

        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "byte-equal" );
    }

    [TestMethod]
    public async Task Probe_ReadsTheDefaultLedger()
    {
        await using var server = await new CouchbaseEphemeralProvisioner().ProvisionAsync( null, default );
        var options = new Dictionary<string, string> { ["bucket-name"] = Host.LedgerBucket, ["mgmt-port"] = server.Metadata["mgmt-port"] };
        var provider = new CouchbaseSquashProvider();
        Assert.AreEqual( 0L, await provider.ProbeLastAppliedVersionAsync( server.ConnectionString, options, default ) );

        await RunAsync( new Host( [typeof( CouchBase )] ), server );
        Assert.AreEqual( 10L, await provider.ProbeLastAppliedVersionAsync( server.ConnectionString, options, default ) );
    }

    // ---- helpers ------------------------------------------------------------

    private static async Task<string> AssertBuildsTheSameStructureAsync( Type[] originals, long from, long to )
    {
        var result = await GenerateAsync( new Host( originals ), from, to );
        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"{failed.Detail}\n{failed.Cause}" );

        var script = new SquashScript( ((SquashGenerationResult.Generated) result).Content );
        var kept = originals.Where( type => type.GetCustomAttribute<MigrationAttribute>()!.Version < from );
        var squash = (from, to) switch
        {
            (1000, 2000) => typeof( SquashOf1000And2000 ),
            (2000, 2000) => typeof( SquashOf2000 ),
            (10, 20) => typeof( SquashOf10And20 ),
            _ => typeof( SquashOf20 )
        };

        var expected = await StructureAsync( new Host( originals ) );
        var actual = await StructureAsync( new Host( [.. kept, squash], script ) );

        Assert.AreEqual( expected, actual );
        return actual;
    }

    private static async Task<string> StructureAsync( Host host )
    {
        await using var server = await new CouchbaseEphemeralProvisioner().ProvisionAsync( null, default );
        return await RunAsync( host, server );
    }

    // Runs the migrations and returns what the cluster says about its buckets, collections and
    // indexes, without the random identifiers and the bucket that the container brings.
    private static async Task<string> RunAsync( Host host, IEphemeralFixture server )
    {
        using var http = new HttpClient { BaseAddress = new Uri( $"http://{server.Metadata["hostname"]}:{server.Metadata["mgmt-port"]}" ) };
        http.DefaultRequestHeaders.Authorization = new( "Basic", Convert.ToBase64String( "Administrator:password"u8 ) );

        var containerBuckets = (await BucketsAsync()).Select( x => (string) x!["name"] ).ToHashSet();

        await using ( var services = (ServiceProvider) await host.ConfigureAsync( new MigrationHostContext( server.ConnectionString ) { ProviderHints = server.Metadata } ) )
            await services.GetRequiredService<CouchbaseMigrationRunner>().RunAsync();

        var structure = new List<string>();
        foreach ( var bucket in (await BucketsAsync()).Where( x => !containerBuckets.Contains( (string) x!["name"] ) ) )
        {
            var name = (string) bucket!["name"];
            string[] settings = ["bucketType", "storageBackend", "evictionPolicy", "replicaNumber", "replicaIndex", "durabilityMinLevel", "conflictResolutionType"];
            structure.Add( $"{name} {string.Join( ' ', settings.Select( x => bucket[x] ) )} {bucket["quota"]!["rawRAM"]} flush:{bucket["controllers"]!["flush"] != null}" );

            var scopes = await http.GetFromJsonAsync<JsonObject>( $"/pools/default/buckets/{name}/scopes" );
            structure.AddRange( scopes!["scopes"]!.AsArray()
                .SelectMany( s => s!["collections"]!.AsArray().Select( c => $"{name} {s["name"]} {c!["name"]} {c["maxTTL"]}" ).Prepend( $"{name} {s["name"]}" ) ) );
        }

        // a build goes on after the migrations end
        JsonNode[] indexes;
        do
        {
            await Task.Delay( TimeSpan.FromSeconds( 3 ) );
            indexes = [.. (await http.GetFromJsonAsync<JsonObject>( "/indexStatus" ))!["indexes"]!.AsArray()];
        } while ( indexes.Any( x => (string) x!["status"] is not ("Ready" or "Created") ) );

        structure.AddRange( indexes
            .Where( x => !containerBuckets.Contains( (string) x!["bucket"] ) )
            .Select( x => $"{x!["status"]} {x["definition"]}" ) );

        return string.Join( '\n', structure.Order( StringComparer.Ordinal ) );

        async Task<JsonArray> BucketsAsync() => await http.GetFromJsonAsync<JsonArray>( "/pools/default/buckets" );
    }

    private static Task<SquashGenerationResult> GenerateAsync( Host host, long from, long to ) =>
        new CouchbaseSquashProvider().GenerateAsync( new SquashRequest
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = _liveProbeContainer.ConnectionString,
            Descriptors = host.Migrations
                .Select( type => new MigrationDescriptor( type, type.GetCustomAttribute<MigrationAttribute>(), [] ) )
                .Where( d => d.Attribute.Version >= from && d.Attribute.Version <= to )
                .ToArray(),
            MigrationHost = host,
            Options = new SquashGenerationOptions { LowerBound = from, UpperBound = to },
            ProviderOptions = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
            {
                ["bucket-name"] = _liveProbeContainer.BucketName,
                ["mgmt-port"] = _liveProbeContainer.MgmtPort.ToString( System.Globalization.CultureInfo.InvariantCulture )
            }
        }, CancellationToken.None );

    private sealed class MigrationSet( Type[] types ) : Assembly
    {
        public override Type[] GetTypes() => types;
    }

    private sealed class Host( Type[] migrations, SquashScript script = null ) : IMigrationHost
    {
        public const string LedgerBucket = "hyperbee";

        public Type[] Migrations => migrations;

        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default )
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddSingleton( script ?? new SquashScript( null ) );
            services.AddCouchbase( opts =>
            {
                opts.ConnectionString = context.ConnectionString;
                opts.WithPasswordAuthentication( "Administrator", "password" );
                opts.BootstrapHttpPort = int.Parse( context.ProviderHints["mgmt-port"] );
            } );
            services.AddCouchbaseMigrations( opts =>
            {
                opts.BucketName = LedgerBucket;
                opts.LockName = "migration-mutex";
                opts.Assemblies = [new MigrationSet( migrations )];
                opts.Profiles.Add( Profile );
                context.OverrideOptions?.Invoke( opts );
            } );

            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }

    public sealed record SquashScript( string Text );

    public abstract class Script( IClusterProvider clusters, ICouchbaseRestApiService restApi, string script ) : Migration
    {
        // what CouchbaseResourceRunner.StatementsFromAsync does with a .pql file
        public override async Task UpAsync( CancellationToken cancellationToken = default ) =>
            await CouchbaseStatementExecutor.RunScriptAsync( await clusters.GetClusterAsync(), restApi, script, cancellationToken );
    }

    [Migration( 10, null, null, true, Profile )]
    public class CouchBase( IClusterProvider c, ICouchbaseRestApiService r ) : Script( c, r, """
        CREATE BUCKET `app` TYPE COUCHBASE RAMQUOTA 100 FLUSH ENABLED;
        CREATE SCOPE `app`.`sales`;
        CREATE COLLECTION `app`.`sales`.`orders`;
        CREATE INDEX `ix_total` ON `app`.`sales`.`orders`(`total`);
        """ );

    // The index names are the same as in the other collection, one index is left deferred, and one
    // is created deferred and built.
    [Migration( 20, null, null, true, Profile )]
    public class CouchFeatures( IClusterProvider c, ICouchbaseRestApiService r ) : Script( c, r, """
        CREATE BUCKET `other-app` TYPE EPHEMERAL RAMQUOTA 100;
        CREATE BUCKET `full` TYPE COUCHBASE RAMQUOTA 100 WITH {"evictionPolicy":"fullEviction","replicaIndex":true};
        CREATE SCOPE `app`.`stock`;
        CREATE COLLECTION `app`.`stock`.`items`;
        CREATE COLLECTION `app`.`_default`.`loose`;
        CREATE INDEX `ix_total` ON `app`.`stock`.`items`(`total`);
        CREATE INDEX `ix_total` ON `app`(`total` DESC, DISTINCT ARRAY v FOR v IN `tags` END, LOWER(`name`)) WHERE `kind` = "a; b -- c // 'd' \"e\"";
        CREATE INDEX `ix_later` ON `app`.`stock`.`items`(`later` INCLUDE MISSING) WITH {"defer_build":true};
        CREATE INDEX `ix_built` ON `app`.`stock`.`items`(`built`) WITH {"defer_build":true};
        CREATE INDEX `ix_built2` ON `app`.`stock`.`items`(`built2`) WITH {"defer_build":true};
        BUILD INDEX ON `app`.`stock`.`items`(`ix_built`, `ix_built2`);
        CREATE PRIMARY INDEX ON `app`.`stock`.`items`;
        """ );

    [Migration( 2001, null, null, true, Profile, Replaces = [1000, 2000] )]
    public class SquashOf1000And2000( IClusterProvider c, ICouchbaseRestApiService r, SquashScript s ) : Script( c, r, s.Text );

    [Migration( 2001, null, null, true, Profile, Replaces = [2000] )]
    public class SquashOf2000( IClusterProvider c, ICouchbaseRestApiService r, SquashScript s ) : Script( c, r, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [10, 20] )]
    public class SquashOf10And20( IClusterProvider c, ICouchbaseRestApiService r, SquashScript s ) : Script( c, r, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [20] )]
    public class SquashOf20( IClusterProvider c, ICouchbaseRestApiService r, SquashScript s ) : Script( c, r, s.Text );

    [Migration( 30, null, null, true, Profile )]
    public class CouchDropsBase( IClusterProvider c, ICouchbaseRestApiService r ) : Script( c, r, "DROP COLLECTION `app`.`sales`.`orders`" );

    [Migration( 35, null, null, true, Profile )]
    public class CouchFunction( IClusterProvider clusters ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default ) =>
            await (await clusters.GetClusterAsync()).QueryAsync<dynamic>( "CREATE FUNCTION plus_one(a) { a + 1 }" );
    }

    [Migration( 40, null, null, true, Profile )]
    public class CouchUnrepeatable( IClusterProvider c, ICouchbaseRestApiService r ) : Script( c, r, $"CREATE BUCKET `b{Guid.NewGuid():n}` RAMQUOTA 100" );

    private static Assembly LoadSampleAssembly()
    {
        var testDir = AppContext.BaseDirectory;
        var candidate = Path.Combine( testDir, "Hyperbee.Migrations.Couchbase.Samples.dll" );
        if ( File.Exists( candidate ) )
            return Assembly.LoadFrom( candidate );

        var tfm = Path.GetFileName( testDir.TrimEnd( Path.DirectorySeparatorChar ) );
        var cfg = Path.GetFileName( Path.GetDirectoryName( testDir.TrimEnd( Path.DirectorySeparatorChar ) ) );
        var repoRoot = Path.GetFullPath( Path.Combine( testDir, "..", "..", "..", "..", ".." ) );
        var fallback = Path.Combine( repoRoot,
            "runners", "samples", "Hyperbee.Migrations.Couchbase.Samples", "bin", cfg!, tfm!,
            "Hyperbee.Migrations.Couchbase.Samples.dll" );
        if ( File.Exists( fallback ) )
            return Assembly.LoadFrom( fallback );

        throw new FileNotFoundException(
            $"Could not locate Hyperbee.Migrations.Couchbase.Samples.dll. Looked in `{candidate}` and `{fallback}`." );
    }

    private static IReadOnlyList<MigrationDescriptor> DescribeSampleMigrations( Assembly assembly )
    {
        var list = new List<MigrationDescriptor>();
        foreach ( var type in assembly.GetTypes() )
        {
            if ( !typeof( Migration ).IsAssignableFrom( type ) || type.IsAbstract )
                continue;
            var attr = type.GetCustomAttributes( typeof( MigrationAttribute ), inherit: false )
                .Cast<MigrationAttribute>()
                .FirstOrDefault();
            if ( attr == null )
                continue;
            list.Add( new MigrationDescriptor( type, attr, Array.Empty<long>() ) );
        }
        return list.OrderBy( d => d.Attribute.Version ).ToArray();
    }
}

#endif
