//#define INTEGRATIONS
using System.Reflection;
using Aerospike.Client;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Aerospike;
using Hyperbee.Migrations.Providers.Aerospike.Resources;
using Hyperbee.Migrations.Providers.Aerospike.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// End-to-end coverage for AerospikeSquashProvider per ADR-0024 Week 2.

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): shared assembly-fixture container, no Docker image build,
// not multi-node. Runs on every PR.
[TestCategory( "Gating" )]
public class AerospikeSquashProviderIntegrationTests
{
    // Other tests discover every migration in this assembly that has no profile.
    private const string Profile = "aerospike-squash";

    private static Assembly _sampleAssembly;

    [ClassInitialize( InheritanceBehavior.None )]
    public static void ClassSetup( TestContext context )
    {
        _sampleAssembly = LoadSampleAssembly();
    }

    [TestMethod]
    public async Task GenerateAsync_AgainstSampleAssembly_ProducesGeneratedResult()
    {
        var provider = new AerospikeSquashProvider();
        var host = MigrationHostDiscovery.Discover( _sampleAssembly );
        var descriptors = DescribeSampleMigrations( _sampleAssembly );
        Assert.IsTrue( descriptors.Count > 0, "Sample assembly must expose at least one [Migration]." );

        // Aerospike strategy needs an IAerospikeClient handle bound to the
        // "live" cluster (used for topology capture). Use the test
        // container's host:port so the live probe path resolves.
        var liveConn = $"{Container.Aerospike.AerospikeTestContainer.Host}:{Container.Aerospike.AerospikeTestContainer.Port}";

        var ctx = new SquashRequest
        {
            SquashName = "Squash_AS_CLI_IT",
            FromVersion = 1,
            ToVersion = descriptors[^1].Attribute.Version,
            ConnectionString = liveConn,
            Descriptors = descriptors,
            MigrationHost = host,
            Options = new SquashGenerationOptions
            {
                LowerBound = 1,
                UpperBound = descriptors[^1].Attribute.Version
            },
            ProviderOptions = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
            {
                ["namespace"] = "test"
            }
        };

        var result = await provider.GenerateAsync( ctx, CancellationToken.None );

        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"GenerateAsync returned Failed: {failed.Detail}\n{failed.Cause}" );

        var gen = (SquashGenerationResult.Generated) result;
        Assert.IsFalse( string.IsNullOrWhiteSpace( gen.Content ), "Generated squash content must be non-empty." );
        Assert.AreEqual( ".pql", provider.SquashFileExtension );
        Assert.IsTrue( gen.Topology.Properties.Count > 0 );
    }

    // ---- the squash on a new cluster, with the real runner ---------------------

    // Generates a squash, deletes the originals, and runs what is left on an empty cluster. The
    // result has to match a cluster that ran the originals.
    [TestMethod]
    [DataRow( 1000L, 3000L )]
    [DataRow( 2000L, 3000L )]
    public async Task Squash_OfTheSample_BuildsTheSameStructure( long from, long to )
    {
        var types = DescribeSampleMigrations( _sampleAssembly ).Select( d => d.Type ).ToArray();

        var actual = await AssertBuildsTheSameStructureAsync( types, from, to );
        StringAssert.Contains( actual, "idx_" );
    }

    [TestMethod]
    [DataRow( 10L, 20L )]
    [DataRow( 20L, 20L )]
    public async Task Squash_OfEveryIndexType_BuildsTheSameStructure( long from, long to ) =>
        await AssertBuildsTheSameStructureAsync( [typeof( AerospikeBase ), typeof( AerospikeFeatures )], from, to );

    [TestMethod]
    [DataRow( typeof( AerospikeDropsBase ), 30L, "Start the range" )]
    [DataRow( typeof( AerospikeListIndex ), 31L, "ix_tags" )]
    [DataRow( typeof( AerospikeUdf ), 32L, "UDF module greet.lua" )]
    public async Task Squash_RangeThatTheSquashCannotHold_IsRefused( Type migration, long version, string reason )
    {
        var result = await GenerateAsync( new Host( [typeof( AerospikeBase ), migration] ), version, version );

        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, reason );
    }

    // A migration that builds something different each time cannot be squashed. Only running the
    // generated script can show that, so this fails if the check is ever left out.
    [TestMethod]
    public async Task Squash_ThatBuildsSomethingElse_IsRefused_UnlessTheCheckIsSkipped()
    {
        var host = new Host( [typeof( AerospikeUnrepeatable )] );

        var result = await GenerateAsync( host, 40, 40 );
        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "byte-equal" );

        Assert.IsInstanceOfType<SquashGenerationResult.Generated>( await GenerateAsync( host, 40, 40, skipVerify: true ) );
    }

    [TestMethod]
    public async Task Probe_ReadsTheDefaultLedger()
    {
        await using var cluster = await new AerospikeEphemeralProvisioner().ProvisionAsync( null, default );
        var provider = new AerospikeSquashProvider();
        Assert.AreEqual( 0L, await provider.ProbeLastAppliedVersionAsync( cluster.ConnectionString, null, default ) );

        await RunAsync( new Host( [typeof( AerospikeBase ), typeof( AerospikeFeatures )] ), cluster.ConnectionString );
        Assert.AreEqual( 20L, await provider.ProbeLastAppliedVersionAsync( cluster.ConnectionString, null, default ) );
    }

    private static async Task<string> AssertBuildsTheSameStructureAsync( Type[] originals, long from, long to )
    {
        var result = await GenerateAsync( new Host( originals ), from, to );
        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"{failed.Detail}\n{failed.Cause}" );

        var generated = (SquashGenerationResult.Generated) result;
        var kept = originals.Where( type => type.GetCustomAttribute<MigrationAttribute>()!.Version < from );
        var squash = from switch
        {
            1000 => typeof( SquashOfTheSample ),
            2000 => typeof( SquashFrom2000 ),
            10 => typeof( SquashOf10And20 ),
            _ => typeof( SquashOf20 )
        };

        // the squash replaces what the provider says it replaces
        CollectionAssert.AreEqual( generated.Replaces.ToArray(), squash.GetCustomAttribute<MigrationAttribute>()!.Replaces );

        await using var first = await new AerospikeEphemeralProvisioner().ProvisionAsync( null, default );
        await using var second = await new AerospikeEphemeralProvisioner().ProvisionAsync( null, default );
        var expected = await RunAsync( new Host( originals ), first.ConnectionString );
        var actual = await RunAsync( new Host( [.. kept, squash], new SquashScript( generated.Content ) ), second.ConnectionString );

        Assert.AreEqual( expected, actual );
        return actual;
    }

    // Runs the migrations and returns what the cluster says about its indexes.
    private static async Task<string> RunAsync( Host host, string connectionString )
    {
        await using var services = (ServiceProvider) await host.ConfigureAsync( new MigrationHostContext( connectionString ) );
        await services.GetRequiredService<AerospikeMigrationRunner>().RunAsync();

        var client = services.GetRequiredService<IAerospikeClient>();
        await AerospikeSnapshotCapture.CaptureAsync( client ); // waits for the indexes
        var indexes = Info.Request( null, client.Nodes[0], "sindex/test" ).Split( ';', StringSplitOptions.RemoveEmptyEntries );
        Assert.AreNotEqual( 0, indexes.Length );
        return string.Join( '\n', indexes.Order( StringComparer.Ordinal ) );
    }

    private static Task<SquashGenerationResult> GenerateAsync( Host host, long from, long to, bool skipVerify = false ) =>
        new AerospikeSquashProvider().GenerateAsync( new SquashRequest
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = $"{Container.Aerospike.AerospikeTestContainer.Host}:{Container.Aerospike.AerospikeTestContainer.Port}",
            Descriptors = host.Migrations
                .Select( type => new MigrationDescriptor( type, type.GetCustomAttribute<MigrationAttribute>(), [] ) )
                .Where( d => d.Attribute.Version >= from && d.Attribute.Version <= to )
                .ToArray(),
            MigrationHost = host,
            Options = new SquashGenerationOptions { LowerBound = from, UpperBound = to, SkipVerifyForTestingOnly = skipVerify }
        }, CancellationToken.None );

    private sealed class MigrationSet( Type[] types ) : Assembly
    {
        public override Type[] GetTypes() => types;
    }

    private sealed class Host( Type[] migrations, SquashScript script = null ) : IMigrationHost
    {
        public Type[] Migrations => migrations;

        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default )
        {
            var address = context.ConnectionString.Split( ':' );
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddSingleton<IAsyncClient>( _ => new AsyncClient( address[0], int.Parse( address[1] ) ) );
            services.AddSingleton<IAerospikeClient>( provider => provider.GetRequiredService<IAsyncClient>() );
            services.AddSingleton( script ?? new SquashScript( null ) );
            services.AddAerospikeMigrations( opts =>
            {
                opts.Assemblies = [new MigrationSet( migrations )];
                opts.Profiles.Add( Profile );
                context.OverrideOptions?.Invoke( opts );
            } );

            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }

    public sealed record SquashScript( string Text );

    public abstract class Script( IAerospikeClient client, string script ) : Migration
    {
        // what AerospikeResourceRunner.StatementsFromAsync does with a .pql file
        public override Task UpAsync( CancellationToken cancellationToken = default ) =>
            AerospikeStatementExecutor.RunScriptAsync( client, script, cancellationToken );
    }

    [Migration( 10, null, null, true, Profile )]
    public class AerospikeBase( IAerospikeClient c ) : Script( c, "CREATE INDEX WAIT ix_email ON test.users (email) STRING;" );

    [Migration( 20, null, null, true, Profile )]
    public class AerospikeFeatures( IAerospikeClient client ) : Script( client, """
        CREATE SET test.orders;
        CREATE INDEX ix_age ON test.users (age) NUMERIC;
        CREATE INDEX ix_place ON test.`or-ders` (place) GEO2DSPHERE;
        CREATE INDEX ix_gone ON test.users (gone);
        DROP INDEX test ix_gone;
        """ )
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            await base.UpAsync( cancellationToken );
            // what a migration can do without the runner
            client.CreateIndex( null, "test", "users", "ix_name", "name", IndexType.STRING );
            client.Put( null, new Key( "test", "seeded", 1 ), new Bin( "a", 1 ) );
        }
    }

    [Migration( 3001, null, null, true, Profile, Replaces = [1000, 2000, 3000] )]
    public class SquashOfTheSample( IAerospikeClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 3001, null, null, true, Profile, Replaces = [2000, 3000] )]
    public class SquashFrom2000( IAerospikeClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [10, 20] )]
    public class SquashOf10And20( IAerospikeClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [20] )]
    public class SquashOf20( IAerospikeClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 30, null, null, true, Profile )]
    public class AerospikeDropsBase( IAerospikeClient c ) : Script( c, "DROP INDEX test ix_email" );

    [Migration( 31, null, null, true, Profile )]
    public class AerospikeListIndex( IAerospikeClient client ) : Migration
    {
        public override Task UpAsync( CancellationToken cancellationToken = default )
        {
            client.CreateIndex( null, "test", "users", "ix_tags", "tags", IndexType.STRING, IndexCollectionType.LIST ).Wait();
            return Task.CompletedTask;
        }
    }

    [Migration( 32, null, null, true, Profile )]
    public class AerospikeUdf( IAerospikeClient client ) : Migration
    {
        public override Task UpAsync( CancellationToken cancellationToken = default )
        {
            client.RegisterUdfString( null, "function greet(rec)\n  return 1\nend\n", "greet.lua", Language.LUA ).Wait();
            return Task.CompletedTask;
        }
    }

    [Migration( 40, null, null, true, Profile )]
    public class AerospikeUnrepeatable( IAerospikeClient c ) : Script( c, $"CREATE INDEX ix_{Guid.NewGuid():n} ON test.users (a)" );

    // ---- helpers -----------------------------------------------------------

    private static Assembly LoadSampleAssembly()
    {
        var testDir = AppContext.BaseDirectory;
        var candidate = Path.Combine( testDir, "Hyperbee.Migrations.Aerospike.Samples.dll" );
        if ( File.Exists( candidate ) )
            return Assembly.LoadFrom( candidate );

        var tfm = Path.GetFileName( testDir.TrimEnd( Path.DirectorySeparatorChar ) );
        var cfg = Path.GetFileName( Path.GetDirectoryName( testDir.TrimEnd( Path.DirectorySeparatorChar ) ) );
        var repoRoot = Path.GetFullPath( Path.Combine( testDir, "..", "..", "..", "..", ".." ) );
        var fallback = Path.Combine( repoRoot,
            "runners", "samples", "Hyperbee.Migrations.Aerospike.Samples", "bin", cfg!, tfm!,
            "Hyperbee.Migrations.Aerospike.Samples.dll" );
        if ( File.Exists( fallback ) )
            return Assembly.LoadFrom( fallback );

        throw new FileNotFoundException(
            $"Could not locate Hyperbee.Migrations.Aerospike.Samples.dll. Looked in `{candidate}` and `{fallback}`." );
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
