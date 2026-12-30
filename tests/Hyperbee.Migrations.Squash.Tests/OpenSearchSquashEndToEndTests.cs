using System.Text.Json.Nodes;
using FluentAssertions;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Grammar;
using Hyperbee.Migrations.Providers.OpenSearch.Resources;
using Hyperbee.Migrations.Providers.OpenSearch.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;
using OpenSearch.Client;

namespace Hyperbee.Migrations.Squash.Tests;

// The strategy's guard rails and the statements that a snapshot is made of. The integration tests
// generate a squash and run it on a real cluster.

[TestClass]
public class OpenSearchSquashEndToEndTests
{
    // ---- snapshot statements -------------------------------------------------

    // Everything here has to survive the way back through the parser of the migration runner.
    [TestMethod]
    public void IndexStatements_KeepTheSettingsAndTheMapping()
    {
        var statements = Indices( """
            { "logs": {
                "aliases": {},
                "mappings": { "properties": {
                    "version": { "type": "keyword" }, "uuid": { "type": "keyword" },
                    "note": { "type": "keyword", "null_value": "a; b -- c // d /* e } \" 'f" } } },
                "settings": { "index": {
                    "creation_date": "1", "uuid": "u", "provided_name": "logs", "version": { "created": "1" },
                    "number_of_shards": "3", "analysis": { "analyzer": { "a": { "type": "custom", "filter": ["z", "b"] } } } } } } }
            """ );

        Run( statements ).Should().ContainSingle().Which.Should().Be( ("CREATE INDEX", Json( """
            { "mappings": { "dynamic": "true", "properties": {
                "note": { "null_value": "a; b -- c // d /* e } \" 'f", "type": "keyword" },
                "uuid": { "type": "keyword" }, "version": { "type": "keyword" } } },
              "settings": { "index": {
                "analysis": { "analyzer": { "a": { "filter": ["z", "b"], "type": "custom" } } }, "number_of_shards": "3" } } }
            """ )) );
    }

    [TestMethod]
    public void IndexStatements_AnAliasWithOptionsStaysInTheIndex()
    {
        var statements = Indices( """
            { "logs": { "mappings": { "dynamic": "strict" }, "settings": { "index": {} },
                "aliases": { "plain": {}, "write": { "is_write_index": true } } } }
            """ );

        statements.Should().HaveCount( 2 );
        statements[0].Should().Contain( "is_write_index" ).And.Contain( "strict" ).And.NotContain( "plain" );
        statements[1].Should().Be( "ALIAS ADD `plain` ON `logs`" );
    }

    [TestMethod]
    public void IndexStatements_LeaveOutTheIndicesOfTheServer_AndReportAClosedOne()
    {
        var statements = Indices( """
            { ".opendistro-ism-config": { "settings": { "index": {} } }, ".ds-events-000001": { "settings": { "index": {} } },
              ".mine": { "settings": { "index": {} } }, "old": { "settings": { "index": { "verified_before_close": "true" } } } }
            """ );

        statements.Should().HaveCount( 2 );
        statements[0].Should().StartWith( "CREATE INDEX `.mine`" );
        statements[1].Should().Be( OpenSearchSnapshotCapture.Unsupported + "closed index old" );
    }

    [TestMethod]
    public void NamedStatements_KeepTheVersionOfATemplate()
    {
        var statements = OpenSearchSnapshotCapture.Named(
            (JsonObject) JsonNode.Parse( """{ "index_templates": [ { "name": "t", "index_template": { "version": 7, "index_patterns": ["a-*"] } } ] }""" ),
            "index_templates", "index_template", "CREATE TEMPLATE" );

        Run( statements ).Should().ContainSingle().Which.Should().Be(
            ("CREATE TEMPLATE", Json( """{ "index_patterns": ["a-*"], "version": 7 }""" )) );
    }

    [TestMethod]
    public void PolicyStatement_LeavesOutWhatTheServerAdds()
    {
        var statement = OpenSearchSnapshotCapture.PolicyStatement( Policy( """[ { "index_patterns": ["logs-*"], "priority": 5, "last_updated_time": 10 } ]""" ) );

        Run( [statement] ).Should().ContainSingle().Which.Should().Be( ("CREATE POLICY", Json( """
            { "policy": { "default_state": "hot", "description": "d",
                "ism_template": [ { "index_patterns": ["logs-*"], "priority": 5 } ], "states": [] } }
            """ )) );
    }

    [TestMethod]
    [DataRow( "logs-1", 11, true )]
    [DataRow( "logs-1", 9, false )] // older than the policy
    [DataRow( "other", 11, false )]
    [DataRow( ".logs-1", 11, false )]
    public void DueAttachments_AreTheNewerIndicesThatMatch( string name, long created, bool due )
    {
        var indices = new JsonObject
        {
            [name] = JsonNode.Parse( $$"""{ "settings": { "index": { "creation_date": "{{created}}" } } }""" )
        };

        OpenSearchSnapshotCapture.DueAttachments( indices, [Policy( """[ { "index_patterns": ["logs-*"], "last_updated_time": 10 } ]""" )] )
            .Should().HaveCount( due ? 1 : 0 );
    }

    [TestMethod]
    public void UnsupportedEntries_NameWhatTheSquashCannotHold()
    {
        static JsonObject Parse( string json ) => (JsonObject) JsonNode.Parse( json );

        var entries = OpenSearchSnapshotCapture.UnsupportedEntries(
            legacyTemplates: Parse( """{ "old": {} }""" ),
            dataStreams: Parse( """{ "data_streams": [ { "name": "events" } ] }""" ),
            searchPipelines: Parse( """{ "sp": {} }""" ),
            scripts: Parse( """{ "metadata": { "stored_scripts": { "s1": {} } } }""" ),
            settings: Parse( """{ "persistent": { "plugins.ism": "1", "action.auto_create_index": "false" } }""" ) );

        entries.Select( x => x[OpenSearchSnapshotCapture.Unsupported.Length..] ).Should().Equal(
            "cluster setting action.auto_create_index \"false\"", "data stream events", "legacy template old {}",
            "search pipeline sp {}", "stored script s1 {}" );
    }

    private static string[] Indices( string json ) =>
        OpenSearchSnapshotCapture.IndexStatements( (JsonObject) JsonNode.Parse( json ) ).ToArray();

    private static JsonObject Policy( string ismTemplate ) => (JsonObject) JsonNode.Parse( $$"""
        { "_id": "p", "_seq_no": 1, "policy": {
            "policy_id": "p", "description": "d", "last_updated_time": 10, "schema_version": 21, "error_notification": null,
            "default_state": "hot", "states": [], "ism_template": {{ismTemplate}} } }
        """ );

    private static string Json( string json ) => JsonNode.Parse( json )!.ToJsonString();

    // what the migration runner reads from the script
    private static (string Verb, string Body)[] Run( IEnumerable<string> statements ) =>
        OpenSearchStatementExecutor.ReadScript( new OpenSearchStatementParser(), SquashSnapshot.ToScript( statements ), ( _, _ ) => null )
            .Select( x => (x.Ast.Verb, x.Body?.ToJsonString()) )
            .ToArray();

    // ---- CaptureAsync guard rails ------------------------------------------

    [TestMethod]
    public async Task CaptureAsync_NullClient_Throws()
    {
        Func<Task> act = () => OpenSearchSnapshotCapture.CaptureAsync( null, "_plugins/_ism" );
        await act.Should().ThrowAsync<ArgumentNullException>().WithParameterName( "client" );
    }

    [TestMethod]
    public async Task CaptureAsync_CancelledToken_Throws()
    {
        var client = Substitute.For<IOpenSearchClient>();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Func<Task> act = () => OpenSearchSnapshotCapture.CaptureAsync( client, "_plugins/_ism", cts.Token );
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    // ---- Strategy guard rails ----------------------------------------------

    private static OpenSearchSquashGenerationContext MakeContext(
        Action<SnapshotCaptureRequest> captureCallback = null )
    {
        var client = Substitute.For<IOpenSearchClient>();

        return new OpenSearchSquashGenerationContext(
            squashName: "Squash_2000",
            squashVersion: 2000,
            client: client,
            captureSnapshotAsync: ( req, _ ) =>
            {
                captureCallback?.Invoke( req );
                return Task.FromResult( new SnapshotCaptureResult( [] ) );
            } );
    }

    private static IReadOnlyList<MigrationDescriptor> MakeDescriptors( params long[] versions )
        => versions
            .Select( v => new MigrationDescriptor(
                Type: typeof( object ),
                Attribute: new MigrationAttribute( v ),
                ResolvedReplaces: Array.Empty<long>() ) )
            .ToList();

    [TestMethod]
    public async Task GenerateAsync_NullContext_ReturnsFailed()
    {
        var strategy = new RestStateDiffStrategy();

        var result = await strategy.GenerateAsync(
            context: null,
            descriptors: MakeDescriptors( 1000 ),
            options: new SquashGenerationOptions() );

        result.Should().BeOfType<SquashGenerationResult.Failed>()
            .Which.Detail.Should().Contain( "OpenSearchSquashGenerationContext" );
    }

    [TestMethod]
    public async Task GenerateAsync_EmptyDescriptors_ReturnsFailed()
    {
        var strategy = new RestStateDiffStrategy();

        var result = await strategy.GenerateAsync(
            context: MakeContext(),
            descriptors: Array.Empty<MigrationDescriptor>(),
            options: new SquashGenerationOptions() );

        result.Should().BeOfType<SquashGenerationResult.Failed>()
            .Which.Detail.Should().Contain( "No migrations supplied" );
    }

    // ---- Context validation ------------------------------------------------

    [TestMethod]
    public void Context_RequiresAllFields()
    {
        var client = Substitute.For<IOpenSearchClient>();
        Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> capture =
            ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( [] ) );

        Action emptyName = () => new OpenSearchSquashGenerationContext( "", 1, client, capture );
        emptyName.Should().Throw<ArgumentException>().WithParameterName( "squashName" );

        Action zeroVersion = () => new OpenSearchSquashGenerationContext( "n", 0, client, capture );
        zeroVersion.Should().Throw<ArgumentException>().WithParameterName( "squashVersion" );

        Action nullClient = () => new OpenSearchSquashGenerationContext( "n", 1, null, capture );
        nullClient.Should().Throw<ArgumentNullException>().WithParameterName( "client" );

        Action nullCapture = () => new OpenSearchSquashGenerationContext( "n", 1, client, null );
        nullCapture.Should().Throw<ArgumentNullException>().WithParameterName( "captureSnapshotAsync" );
    }

    [TestMethod]
    public void Context_ExposesConstructorArguments()
    {
        var ctx = MakeContext();
        ctx.SquashName.Should().Be( "Squash_2000" );
        ctx.SquashVersion.Should().Be( 2000 );
    }

    // ---- Source-scan refusal gate (Task 2.7) -------------------------------

    [TestMethod]
    public async Task GenerateAsync_SourceScanFindsUnannotated_ReturnsFailedWithDiagnostic()
    {
        var tempRoot = Path.Combine( Path.GetTempPath(), "opensearch-scanner-" + Guid.NewGuid().ToString( "N" ) );
        Directory.CreateDirectory( tempRoot );
        try
        {
            File.WriteAllText( Path.Combine( tempRoot, "SeedUsers.cs" ), """
                using Hyperbee.Migrations;
                namespace App;
                [Migration(2000)]
                public class SeedUsers : Migration
                {
                    public override async Task UpAsync(CancellationToken ct)
                    {
                        await _client.IndexAsync(new User { Id = "u1" });
                    }
                }
                """ );

            var strategy = new RestStateDiffStrategy
            {
                MigrationSourceRoot = tempRoot
            };

            var result = await strategy.GenerateAsync(
                context: MakeContext(),
                descriptors: MakeDescriptors( 2000 ),
                options: new SquashGenerationOptions() );

            result.Should().BeOfType<SquashGenerationResult.Failed>();
            var failed = (SquashGenerationResult.Failed) result;
            failed.Detail.Should().Contain( "ADR-0019 A5" );
            failed.Detail.Should().Contain( "SeedUsers" );
            failed.Detail.Should().Contain( "[DataMigration]" );
        }
        finally
        {
            try { Directory.Delete( tempRoot, recursive: true ); } catch { }
        }
    }

    [TestMethod]
    public async Task GenerateAsync_SourceScanAllAnnotated_ProceedsPastScanGate()
    {
        var tempRoot = Path.Combine( Path.GetTempPath(), "opensearch-scanner-" + Guid.NewGuid().ToString( "N" ) );
        Directory.CreateDirectory( tempRoot );
        try
        {
            File.WriteAllText( Path.Combine( tempRoot, "SeedUsers.cs" ), """
                using Hyperbee.Migrations;
                namespace App;
                [Migration(2000)]
                [DataMigration]
                public class SeedUsers : Migration
                {
                    public override async Task UpAsync(CancellationToken ct)
                    {
                        await _client.IndexAsync(new User { Id = "u1" });
                    }
                }
                """ );

            var strategy = new RestStateDiffStrategy
            {
                MigrationSourceRoot = tempRoot
            };

            var result = await strategy.GenerateAsync(
                context: MakeContext(),
                descriptors: MakeDescriptors( 2000 ),
                options: new SquashGenerationOptions() );

            // The scan gate passes; the strategy continues to topology
            // capture which fails against the substitute client. Diagnostic
            // must NOT mention ADR-0019 A5 (that's the scan refusal text).
            result.Should().BeOfType<SquashGenerationResult.Failed>();
            var failed = (SquashGenerationResult.Failed) result;
            failed.Detail.Should().NotContain( "ADR-0019 A5" );
        }
        finally
        {
            try { Directory.Delete( tempRoot, recursive: true ); } catch { }
        }
    }
}
