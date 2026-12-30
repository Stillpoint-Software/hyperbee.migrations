//#define INTEGRATIONS
using System.Reflection;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MongoDB;
using Hyperbee.Migrations.Providers.MongoDB.Resources;
using Hyperbee.Migrations.Providers.MongoDB.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// End-to-end coverage for MongoDBSquashProvider per ADR-0024 Week 2.

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): shared assembly-fixture container, no Docker image build,
// not multi-node. Runs on every PR.
[TestCategory( "Gating" )]
public class MongoDBSquashProviderIntegrationTests
{
    // Other tests discover every migration in this assembly that has no profile.
    private const string Profile = "mongodb-squash";

    private static Assembly _sampleAssembly;

    [ClassInitialize( InheritanceBehavior.None )]
    public static void ClassSetup( TestContext context )
    {
        _sampleAssembly = LoadSampleAssembly();
    }

    [TestMethod]
    public async Task GenerateAsync_AgainstSampleAssembly_ProducesGeneratedResult()
    {
        var provider = new MongoDBSquashProvider();
        var host = MigrationHostDiscovery.Discover( _sampleAssembly );
        var descriptors = DescribeSampleMigrations( _sampleAssembly );
        Assert.IsTrue( descriptors.Count > 0 );

        // MongoDB live probe uses the shared test container.
        var liveConn = Container.MongoDb.MongoDbTestContainer.ConnectionString
            ?? throw new InvalidOperationException( "MongoDbTestContainer not initialized." );

        var ctx = new SquashRequest
        {
            SquashName = "Squash_Mongo_CLI_IT",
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
                ["database-name"] = "test"
            }
        };

        var result = await provider.GenerateAsync( ctx, CancellationToken.None );

        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"GenerateAsync returned Failed: {failed.Detail}\n{failed.Cause}" );

        var gen = (SquashGenerationResult.Generated) result;
        Assert.IsFalse( string.IsNullOrWhiteSpace( gen.Content ) );
        Assert.AreEqual( ".pql", provider.SquashFileExtension );
        Assert.IsTrue( gen.Topology.Properties.Count > 0 );
    }

    // ---- the squash on a new server, with the real runner ----------------------

    // Generates a squash, deletes the originals, and runs what is left on an empty server. The
    // result has to match a server that ran the originals.
    [TestMethod]
    [DataRow( 1000L, 2000L )]
    [DataRow( 2000L, 2000L )]
    public async Task Squash_OfTheSample_BuildsTheSameStructure( long from, long to )
    {
        var types = DescribeSampleMigrations( _sampleAssembly )
            .Where( d => d.Attribute.Version <= to )
            .Select( d => d.Type )
            .ToArray();

        var actual = await AssertBuildsTheSameStructureAsync( types, from, to );
        StringAssert.Contains( actual, "idx_users_email" );
    }

    [TestMethod]
    [DataRow( 10L, 20L )]
    [DataRow( 20L, 20L )]
    public async Task Squash_OfViewsValidatorsAndIndexOptions_BuildsTheSameStructure( long from, long to ) =>
        await AssertBuildsTheSameStructureAsync( [typeof( MongoBase ), typeof( MongoFeatures )], from, to );

    [TestMethod]
    public async Task Squash_RangeThatChangesAnEarlierCollection_IsRefused()
    {
        var result = await GenerateAsync( new Host( [typeof( MongoBase ), typeof( MongoAltersBase )] ), 30, 30 );

        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "Start the range" );
    }

    // A migration that builds something different each time cannot be squashed. Only running the
    // generated script can show that, so this fails if the check is ever left out.
    [TestMethod]
    public async Task Squash_ThatBuildsSomethingElse_IsRefused_UnlessTheCheckIsSkipped()
    {
        var host = new Host( [typeof( MongoUnrepeatable )] );

        var result = await GenerateAsync( host, 40, 40 );
        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "byte-equal" );

        Assert.IsInstanceOfType<SquashGenerationResult.Generated>( await GenerateAsync( host, 40, 40, skipVerify: true ) );
    }

    [TestMethod]
    public async Task Probe_ReadsTheDefaultLedger()
    {
        await using var server = await new MongoDBEphemeralProvisioner().ProvisionAsync( null, default );
        var options = new Dictionary<string, string> { ["database-name"] = MongoDBMigrationOptions.DefaultDatabase };
        var provider = new MongoDBSquashProvider();
        Assert.AreEqual( 0L, await provider.ProbeLastAppliedVersionAsync( server.ConnectionString, options, default ) );

        await RunAsync( new Host( [typeof( MongoBase ), typeof( MongoFeatures )] ), server.ConnectionString );
        Assert.AreEqual( 20L, await provider.ProbeLastAppliedVersionAsync( server.ConnectionString, options, default ) );
    }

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

        await using var first = await new MongoDBEphemeralProvisioner().ProvisionAsync( null, default );
        await using var second = await new MongoDBEphemeralProvisioner().ProvisionAsync( null, default );
        var expected = await RunAsync( new Host( originals ), first.ConnectionString );
        var actual = await RunAsync( new Host( [.. kept, squash], script ), second.ConnectionString );

        Assert.AreEqual( expected, actual );
        return actual;
    }

    // Runs the migrations and returns what the server says about its collections and indexes.
    private static async Task<string> RunAsync( Host host, string connectionString )
    {
        await using ( var services = (ServiceProvider) await host.ConfigureAsync( new MigrationHostContext( connectionString ) ) )
            await services.GetRequiredService<MongoDBMigrationRunner>().RunAsync();

        var client = new MongoClient( connectionString );
        var structure = new List<string>();

        foreach ( var name in (await (await client.ListDatabaseNamesAsync()).ToListAsync()).Except( ["admin", "config", "local"] ) )
        {
            var database = client.GetDatabase( name );
            foreach ( var collection in await (await database.ListCollectionsAsync()).ToListAsync() )
            {
                collection["info"].AsBsonDocument.Remove( "uuid" );
                structure.Add( $"{name} {collection}" );

                if ( collection["type"] != "view" )
                    structure.AddRange( (await (await database.GetCollection<BsonDocument>( collection["name"].AsString ).Indexes.ListAsync()).ToListAsync())
                        .Select( index => $"{name} {collection["name"]} {index}" ) );
            }
        }

        return string.Join( '\n', structure.Order( StringComparer.Ordinal ) );
    }

    private static Task<SquashGenerationResult> GenerateAsync( Host host, long from, long to, bool skipVerify = false ) =>
        new MongoDBSquashProvider().GenerateAsync( new SquashRequest
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = Container.MongoDb.MongoDbTestContainer.ConnectionString,
            Descriptors = host.Migrations
                .Select( type => new MigrationDescriptor( type, type.GetCustomAttribute<MigrationAttribute>(), [] ) )
                .Where( d => d.Attribute.Version >= from && d.Attribute.Version <= to )
                .ToArray(),
            MigrationHost = host,
            Options = new SquashGenerationOptions { LowerBound = from, UpperBound = to, SkipVerifyForTestingOnly = skipVerify },
            ProviderOptions = new Dictionary<string, string> { ["database-name"] = "app" }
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
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddSingleton<IMongoClient>( new MongoClient( context.ConnectionString ) );
            services.AddSingleton( script ?? new SquashScript( null ) );
            services.AddMongoDBMigrations( opts =>
            {
                opts.Assemblies = [new MigrationSet( migrations )];
                opts.Profiles.Add( Profile );
                context.OverrideOptions?.Invoke( opts );
            } );

            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }

    public sealed record SquashScript( string Text );

    public abstract class Script( IMongoClient client, string script ) : Migration
    {
        // what MongoDBResourceRunner.StatementsFromAsync does with a .pql file
        public override Task UpAsync( CancellationToken cancellationToken = default ) =>
            MongoDBStatementExecutor.RunScriptAsync( client, script, cancellationToken );
    }

    [Migration( 10, null, null, true, Profile )]
    public class MongoBase( IMongoClient c ) : Script( c, """
        CREATE COLLECTION app.users;
        CREATE UNIQUE INDEX ix_email ON app.users (email);
        """ );

    [Migration( 20, null, null, true, Profile )]
    public class MongoFeatures( IMongoClient client ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            var app = client.GetDatabase( "app" );
            foreach ( var command in new[]
            {
                """{ create: "orders", validator: { $jsonSchema: { bsonType: "object", required: ["v", "ns"], properties: { v: { bsonType: "long" }, ns: { enum: ["a; b", "-- c", "// d"] } } } }, validationAction: "warn" }""",
                """{ create: "a_view", viewOn: "orders", pipeline: [ { $match: { total: { $gt: NumberLong(5) } } }, { $sort: { b: 1, a: -1 } } ] }""",
                """{ create: "log", capped: true, size: 8192, max: 100 }""",
                """{ create: "metrics", timeseries: { timeField: "at", metaField: "sensor", granularity: "minutes" }, expireAfterSeconds: 86400 }""",
                """{ create: "names", collation: { locale: "fr", strength: 1 } }""",
                """
                { createIndexes: "orders", indexes: [
                    { key: { b: 1, a: -1 }, name: "ix_ba", partialFilterExpression: { total: { $gt: 10.0 } } },
                    { key: { a: 1, b: 1 }, name: "ix_ab", sparse: true },
                    { key: { at: 1 }, name: "ttl", expireAfterSeconds: 3600 },
                    { key: { title: "text", body: "text" }, name: "search", weights: { title: 10 } },
                    { key: { place: "2dsphere" }, name: "geo" },
                    { key: { "$**": 1 }, name: "wild", wildcardProjection: { secret: 0 } },
                    { key: { id: "hashed" }, name: "hash" } ] }
                """,
                """{ createIndexes: "users", indexes: [ { key: { name: 1 }, name: "ix_name", collation: { locale: "en", strength: 2 } } ] }"""
            } )
            {
                await app.RunCommandAsync<BsonDocument>( BsonDocument.Parse( command ), cancellationToken: cancellationToken );
            }

            // a second database, and a collection that only a write creates
            await client.GetDatabase( "audit-log" ).GetCollection<BsonDocument>( "events" )
                .InsertOneAsync( new BsonDocument( "x", 1 ), cancellationToken: cancellationToken );
        }
    }

    [Migration( 2001, null, null, true, Profile, Replaces = [1000, 2000] )]
    public class SquashOf1000And2000( IMongoClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 2001, null, null, true, Profile, Replaces = [2000] )]
    public class SquashOf2000( IMongoClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [10, 20] )]
    public class SquashOf10And20( IMongoClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [20] )]
    public class SquashOf20( IMongoClient c, SquashScript s ) : Script( c, s.Text );

    [Migration( 30, null, null, true, Profile )]
    public class MongoAltersBase( IMongoClient c ) : Script( c, "RUN COMMAND ON app { collMod: \"users\", validator: { email: { $exists: true } } }" );

    [Migration( 40, null, null, true, Profile )]
    public class MongoUnrepeatable( IMongoClient c ) : Script( c, $"CREATE COLLECTION app.t_{Guid.NewGuid():n}" );

    private static Assembly LoadSampleAssembly()
    {
        var testDir = AppContext.BaseDirectory;
        var candidate = Path.Combine( testDir, "Hyperbee.Migrations.MongoDB.Samples.dll" );
        if ( File.Exists( candidate ) )
            return Assembly.LoadFrom( candidate );

        var tfm = Path.GetFileName( testDir.TrimEnd( Path.DirectorySeparatorChar ) );
        var cfg = Path.GetFileName( Path.GetDirectoryName( testDir.TrimEnd( Path.DirectorySeparatorChar ) ) );
        var repoRoot = Path.GetFullPath( Path.Combine( testDir, "..", "..", "..", "..", ".." ) );
        var fallback = Path.Combine( repoRoot,
            "runners", "samples", "Hyperbee.Migrations.MongoDB.Samples", "bin", cfg!, tfm!,
            "Hyperbee.Migrations.MongoDB.Samples.dll" );
        if ( File.Exists( fallback ) )
            return Assembly.LoadFrom( fallback );

        throw new FileNotFoundException(
            $"Could not locate Hyperbee.Migrations.MongoDB.Samples.dll. Looked in `{candidate}` and `{fallback}`." );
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
