//#define INTEGRATIONS
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.OpenSearch;
using Hyperbee.Migrations.Providers.OpenSearch.Resources;
using Hyperbee.Migrations.Providers.OpenSearch.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OpenSearch.Client;
using OpenSearch.Net;
using HttpMethod = OpenSearch.Net.HttpMethod;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// End-to-end coverage for OpenSearchSquashProvider per ADR-0024 Week 2.

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): shared assembly-fixture container, no Docker image build,
// not multi-node. Runs on every PR.
[TestCategory( "Gating" )]
public class OpenSearchSquashProviderIntegrationTests
{
    // Other tests discover every migration in this assembly that has no profile.
    private const string Profile = "opensearch-squash";

    private static Assembly _sampleAssembly;

    [ClassInitialize( InheritanceBehavior.None )]
    public static void ClassSetup( TestContext context )
    {
        _sampleAssembly = LoadSampleAssembly();
    }

    [TestMethod]
    public async Task GenerateAsync_AgainstSampleAssembly_ProducesGeneratedResult()
    {
        var provider = new OpenSearchSquashProvider();
        var host = MigrationHostDiscovery.Discover( _sampleAssembly );
        var descriptors = DescribeSampleMigrations( _sampleAssembly );
        Assert.IsTrue( descriptors.Count > 0, "Sample assembly must expose at least one [Migration]." );

        // OpenSearch strategy needs an OpenSearchClient handle bound to the
        // live cluster (topology capture).
        var liveEndpoint = Container.OpenSearch.OpenSearchTestContainer.Endpoint;

        var ctx = new SquashRequest
        {
            SquashName = "Squash_OS_CLI_IT",
            FromVersion = 1,
            ToVersion = descriptors[^1].Attribute.Version,
            ConnectionString = liveEndpoint.ToString(),
            Descriptors = descriptors,
            MigrationHost = host,
            Options = new SquashGenerationOptions
            {
                LowerBound = 1,
                UpperBound = descriptors[^1].Attribute.Version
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
    [DataRow( 1000L, 9000L )]
    [DataRow( 3000L, 9000L )]
    public async Task Squash_OfTheSample_BuildsTheSameStructure( long from, long to )
    {
        var types = DescribeSampleMigrations( _sampleAssembly )
            .Where( d => d.Attribute.Version <= to )
            .Select( d => d.Type )
            .ToArray();

        var actual = await AssertBuildsTheSameStructureAsync( types, from, to );
        StringAssert.Contains( actual, "sample_app_events_lifecycle" );
    }

    [TestMethod]
    [DataRow( 10L, 20L )]
    [DataRow( 20L, 20L )]
    public async Task Squash_OfTemplatesPipelinesPoliciesAndAliases_BuildsTheSameStructure( long from, long to ) =>
        await AssertBuildsTheSameStructureAsync( [typeof( OpenSearchBase ), typeof( OpenSearchFeatures )], from, to );

    [TestMethod]
    [DataRow( typeof( OpenSearchAltersBase ), 30L, "Start the range" )]
    [DataRow( typeof( OpenSearchStoredScript ), 31L, "stored script greet" )]
    public async Task Squash_RangeThatTheSquashCannotHold_IsRefused( Type migration, long version, string reason )
    {
        var result = await GenerateAsync( new Host( [typeof( OpenSearchBase ), migration] ), version, version );

        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, reason );
    }

    // A migration that builds something different each time cannot be squashed. Only running the
    // generated script can show that, so this fails if the check is ever left out.
    [TestMethod]
    public async Task Squash_ThatBuildsSomethingElse_IsRefused_UnlessTheCheckIsSkipped()
    {
        var host = new Host( [typeof( OpenSearchUnrepeatable )] );

        var result = await GenerateAsync( host, 40, 40 );
        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "byte-equal" );

        Assert.IsInstanceOfType<SquashGenerationResult.Generated>( await GenerateAsync( host, 40, 40, skipVerify: true ) );
    }

    [TestMethod]
    public async Task Probe_ReadsTheDefaultLedger()
    {
        await using var cluster = await new OpenSearchEphemeralProvisioner().ProvisionAsync( null, default );
        var provider = new OpenSearchSquashProvider();
        Assert.AreEqual( 0L, await provider.ProbeLastAppliedVersionAsync( cluster.ConnectionString, null, default ) );

        await RunAsync( new Host( [typeof( OpenSearchBase ), typeof( OpenSearchFeatures )] ), cluster.ConnectionString );
        await Client( cluster.ConnectionString ).Indices.RefreshAsync( Indices.All );
        Assert.AreEqual( 20L, await provider.ProbeLastAppliedVersionAsync( cluster.ConnectionString, null, default ) );
    }

    private static async Task<string> AssertBuildsTheSameStructureAsync( Type[] originals, long from, long to )
    {
        var result = await GenerateAsync( new Host( originals ), from, to );
        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"{failed.Detail}\n{failed.Cause}" );

        var generated = (SquashGenerationResult.Generated) result;
        var kept = originals.Where( type => type.GetCustomAttribute<MigrationAttribute>()!.Version < from );
        var squash = (from, to) switch
        {
            (1000, _) => typeof( SquashOfTheSample ),
            (3000, _) => typeof( SquashFrom3000 ),
            (10, _) => typeof( SquashOf10And20 ),
            _ => typeof( SquashOf20 )
        };

        // the squash replaces what the provider says it replaces
        CollectionAssert.AreEqual( generated.Replaces.ToArray(), squash.GetCustomAttribute<MigrationAttribute>()!.Replaces );

        await using var first = await new OpenSearchEphemeralProvisioner().ProvisionAsync( null, default );
        await using var second = await new OpenSearchEphemeralProvisioner().ProvisionAsync( null, default );
        var expected = await RunAsync( new Host( originals ), first.ConnectionString );
        var actual = await RunAsync( new Host( [.. kept, squash], new SquashScript( generated.Content ) ), second.ConnectionString );

        Assert.AreEqual( expected, actual );
        return actual;
    }

    private static OpenSearchClient Client( string connectionString ) =>
        new( new ConnectionSettings( new Uri( connectionString ) ).DefaultIndex( "unused" ) );

    // Runs the migrations and returns what the cluster says about its structure.
    private static async Task<string> RunAsync( Host host, string connectionString )
    {
        await using ( var services = (ServiceProvider) await host.ConfigureAsync( new MigrationHostContext( connectionString ) ) )
            await services.GetRequiredService<OpenSearchMigrationRunner>().RunAsync();

        // the cluster attaches policies in the background, and this waits for it
        await OpenSearchSnapshotCapture.CaptureAsync( Client( connectionString ), "_plugins/_ism" );

        using var http = new HttpClient { BaseAddress = new Uri( connectionString ) };
        var structure = new List<string>();
        foreach ( var path in new[]
        {
            "_all?expand_wildcards=all", "_index_template", "_component_template", "_ingest/pipeline",
            "_plugins/_ism/policies?size=100", "_plugins/_ism/explain/*?size=100"
        } )
        {
            // 404 when there are none
            var json = await (await http.GetAsync( path )).Content.ReadAsStringAsync();
            // what differs between two clusters, and the default for a mapping that says nothing
            json = Regex.Replace( json, "\"(creation_date|uuid|index_uuid|last_updated_time|_seq_no|_primary_term|schema_version)\":(\"[^\"]*\"|-?\\d+),?", "" );
            json = json.Replace( "\"dynamic\":\"true\",", "" ).Replace( "\"dynamic\":\"true\"", "" ).Replace( ",}", "}" );
            structure.Add( $"{path}\n{Sorted( JsonNode.Parse( json ) )!.ToJsonString( new JsonSerializerOptions { WriteIndented = true } )}" );
        }

        return string.Join( '\n', structure );

        // the indices of the plugins come and go
        static JsonNode Sorted( JsonNode node ) => node switch
        {
            JsonObject o => new JsonObject( o
                .Where( x => !Regex.IsMatch( x.Key, "^\\.(plugins|opendistro|opensearch)" ) )
                .OrderBy( x => x.Key, StringComparer.Ordinal )
                .Select( x => KeyValuePair.Create( x.Key, Sorted( x.Value ) ) ) ),
            // templates and policies come in any order, everything else in the order that was written
            JsonArray a => new JsonArray( a.Select( Sorted )
                .OrderBy( x => x is JsonObject o ? (string)(o["index_template"] is null && o["component_template"] is null ? o["_id"] : o["name"]) : null, StringComparer.Ordinal )
                .ToArray() ),
            _ => node?.DeepClone()
        };
    }

    private static Task<SquashGenerationResult> GenerateAsync( Host host, long from, long to, bool skipVerify = false ) =>
        new OpenSearchSquashProvider().GenerateAsync( new SquashRequest
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = Container.OpenSearch.OpenSearchTestContainer.Endpoint.ToString(),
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
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddSingleton<IOpenSearchClient>( Client( context.ConnectionString ) );
            services.AddSingleton( script ?? new SquashScript( null ) );
            services.AddOpenSearchMigrations( opts =>
            {
                opts.Assemblies = [new MigrationSet( migrations )];
                opts.Profiles.Add( Profile );
                context.OverrideOptions?.Invoke( opts );
            } );

            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }

    public sealed record SquashScript( string Text );

    // what StatementsFromAsync does with a .pql file
    public abstract class Script<T>( OpenSearchResourceRunner<T> runner, string script ) : Migration where T : Migration
    {
        public override Task UpAsync( CancellationToken cancellationToken = default ) =>
            runner.RunStatementsFromScriptAsync( script, cancellationToken );
    }

    [Migration( 10, null, null, true, Profile )]
    public class OpenSearchBase( OpenSearchResourceRunner<OpenSearchBase> r ) : Script<OpenSearchBase>( r, """
        CREATE INDEX users WITH BODY { "mappings": { "properties": { "email": { "type": "keyword" } } } };
        CREATE TEMPLATE base WITH BODY { "index_patterns": ["base-*"], "version": 3 };
        """ );

    [Migration( 20, null, null, true, Profile )]
    public class OpenSearchFeatures( OpenSearchResourceRunner<OpenSearchFeatures> runner, IOpenSearchClient client ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            await runner.RunStatementsFromScriptAsync( """
                CREATE PIPELINE `stamp` WITH BODY { "description": "a; b -- c // d", "processors": [
                    { "set": { "field": "at", "value": "{{_ingest.timestamp}}" } },
                    { "script": { "lang": "painless", "source": "if (ctx.v == null) { ctx.v = \"x;y\"; } // it's" } } ] };

                CREATE INDEX before-1 WITH BODY { "mappings": { "properties": { "a": { "type": "keyword" } } } };

                CREATE COMPONENT parts WITH BODY { "version": 2, "template": { "mappings": { "properties": {
                    "version": { "type": "keyword" }, "uuid": { "type": "keyword" }, "seq_no": { "type": "long" } } } } };
                CREATE TEMPLATE events WITH BODY { "index_patterns": ["events-*", "before-*"], "composed_of": ["parts"], "priority": 7,
                    "template": { "settings": { "number_of_replicas": 0, "refresh_interval": "9s" }, "aliases": { "all-events": {} } } };
                CREATE POLICY auto WITH BODY { "policy": { "description": "d", "default_state": "hot",
                    "states": [ { "name": "hot", "actions": [ { "rollover": { "min_doc_count": 5 } } ],
                                  "transitions": [ { "state_name": "gone", "conditions": { "min_index_age": "30d" } } ] },
                                { "name": "gone", "actions": [ { "delete": {} } ], "transitions": [] } ],
                    "ism_template": [ { "index_patterns": ["events-*", "before-*"], "priority": 9 } ] } };
                CREATE POLICY manual WITH BODY { "policy": { "description": "m", "default_state": "s", "states": [ { "name": "s", "actions": [], "transitions": [] } ] } };
                CREATE INDEX events-1;
                CREATE INDEX .hidden-by-name;
                CREATE INDEX sorted WITH BODY { "settings": { "index": { "sort.field": "at", "sort.order": "desc" } }, "mappings": { "properties": { "at": { "type": "date" } } } };

                CREATE INDEX text WITH BODY {
                    "settings": { "index": { "default_pipeline": "stamp", "max_result_window": 77,
                        "analysis": { "filter": { "syn": { "type": "synonym", "synonyms": ["b, a"] } },
                                      "analyzer": { "mine": { "tokenizer": "standard", "filter": ["lowercase", "syn"] } } } } },
                    "mappings": { "_source": { "excludes": ["secret"] }, "dynamic_templates": [ { "s": { "match": "s_*", "mapping": { "type": "keyword" } } } ],
                        "properties": { "at": { "type": "date" }, "body": { "type": "text", "analyzer": "mine", "fields": { "raw": { "type": "keyword" } } },
                                        "items": { "type": "nested", "properties": { "creation_date": { "type": "date" } } } } } };
                ALIAS ADD plain ON text;
                ALIAS ADD people ON users;
                """, cancellationToken );

            // more indices than the ISM API returns on one page
            for ( var i = 0; i < 22; i++ )
                await runner.RunStatementsFromScriptAsync( $"CREATE INDEX many-{i:00}", cancellationToken );
            await runner.RunStatementsFromScriptAsync( "APPLY POLICY manual TO many-*", cancellationToken );

            // what a migration can do without the runner
            var ll = client.LowLevel;
            async Task Send( HttpMethod method, string path, string body )
            {
                var response = await ll.DoRequestAsync<StringResponse>( method, path, cancellationToken, PostData.String( body ) );
                Assert.IsTrue( response.Success, response.Body );
            }

            await Send( HttpMethod.PUT, "open", """{ "settings": { "number_of_replicas": 0 } }""" );
            await Send( HttpMethod.POST, "_aliases", """
                { "actions": [
                    { "add": { "index": "open", "alias": "filtered", "filter": { "term": { "kind": "a" } }, "routing": "1" } },
                    { "add": { "index": "open", "alias": "writes", "is_write_index": true } } ] }
                """ );
            // the index finds out about its fields from a document
            await Send( HttpMethod.PUT, "open/_doc/1", """{ "kind": "a", "n": 1 }""" );
        }
    }

    [Migration( 9001, null, null, true, Profile, Replaces = [1000, 2000, 3000, 4000, 5000, 6000, 7000, 8000, 9000] )]
    public class SquashOfTheSample( OpenSearchResourceRunner<SquashOfTheSample> r, SquashScript s ) : Script<SquashOfTheSample>( r, s.Text );

    [Migration( 9001, null, null, true, Profile, Replaces = [3000, 4000, 5000, 6000, 7000, 8000, 9000] )]
    public class SquashFrom3000( OpenSearchResourceRunner<SquashFrom3000> r, SquashScript s ) : Script<SquashFrom3000>( r, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [10, 20] )]
    public class SquashOf10And20( OpenSearchResourceRunner<SquashOf10And20> r, SquashScript s ) : Script<SquashOf10And20>( r, s.Text );

    [Migration( 21, null, null, true, Profile, Replaces = [20] )]
    public class SquashOf20( OpenSearchResourceRunner<SquashOf20> r, SquashScript s ) : Script<SquashOf20>( r, s.Text );

    [Migration( 30, null, null, true, Profile )]
    public class OpenSearchAltersBase( OpenSearchResourceRunner<OpenSearchAltersBase> r ) : Script<OpenSearchAltersBase>( r,
        """UPDATE MAPPING ON users WITH BODY { "properties": { "name": { "type": "text" } } }""" );

    [Migration( 31, null, null, true, Profile )]
    public class OpenSearchStoredScript( IOpenSearchClient client ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default ) =>
            await client.LowLevel.PutScriptAsync<StringResponse>( "greet", PostData.String( """{ "script": { "lang": "painless", "source": "1" } }""" ), ctx: cancellationToken );
    }

    [Migration( 40, null, null, true, Profile )]
    public class OpenSearchUnrepeatable( OpenSearchResourceRunner<OpenSearchUnrepeatable> r ) : Script<OpenSearchUnrepeatable>( r, $"CREATE INDEX t-{Guid.NewGuid():n}" );

    private static Assembly LoadSampleAssembly()
    {
        var testDir = AppContext.BaseDirectory;
        var candidate = Path.Combine( testDir, "Hyperbee.Migrations.OpenSearch.Samples.dll" );
        if ( File.Exists( candidate ) )
            return Assembly.LoadFrom( candidate );

        var tfm = Path.GetFileName( testDir.TrimEnd( Path.DirectorySeparatorChar ) );
        var cfg = Path.GetFileName( Path.GetDirectoryName( testDir.TrimEnd( Path.DirectorySeparatorChar ) ) );
        var repoRoot = Path.GetFullPath( Path.Combine( testDir, "..", "..", "..", "..", ".." ) );
        var fallback = Path.Combine( repoRoot,
            "runners", "samples", "Hyperbee.Migrations.OpenSearch.Samples", "bin", cfg!, tfm!,
            "Hyperbee.Migrations.OpenSearch.Samples.dll" );
        if ( File.Exists( fallback ) )
            return Assembly.LoadFrom( fallback );

        throw new FileNotFoundException(
            $"Could not locate Hyperbee.Migrations.OpenSearch.Samples.dll. Looked in `{candidate}` and `{fallback}`." );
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
            // Squash codegen captures structural state. `journal: false`
            // migrations are ongoing-reconciliation steps that run against
            // populated clusters (e.g., sample 9001 re-applies an ISM
            // policy to a `*-suffixed` index pattern that has no matches
            // on a fresh ephemeral cluster). They are not part of the
            // schema baseline a squash subsumes, so exclude them from
            // the descriptor set.
            if ( !attr.Journal )
                continue;
            list.Add( new MigrationDescriptor( type, attr, Array.Empty<long>() ) );
        }
        return list.OrderBy( d => d.Attribute.Version ).ToArray();
    }
}

#endif
