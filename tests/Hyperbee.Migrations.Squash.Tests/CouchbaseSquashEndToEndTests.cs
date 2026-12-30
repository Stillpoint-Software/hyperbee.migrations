using System.Text.Json.Nodes;
using Couchbase;
using Couchbase.KeyValue;
using Couchbase.Management.Buckets;
using FluentAssertions;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Couchbase.Parsers;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Hyperbee.Migrations.Providers.Couchbase.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;

namespace Hyperbee.Migrations.Squash.Tests;

// The strategy's guard rails and the statements that a snapshot is made of. The integration tests
// generate a squash and run it on a real cluster.

[TestClass]
public class CouchbaseSquashEndToEndTests
{
    // ---- snapshot statements -------------------------------------------------

    private static JsonObject Index( string name, string definition, string status, string bucket = "app", string scope = "_default", string collection = "_default" ) => new()
    {
        ["bucket"] = bucket,
        ["scope"] = scope,
        ["collection"] = collection,
        ["indexName"] = name,
        ["definition"] = definition,
        ["status"] = status
    };

    private static IReadOnlyList<string> IndexStatements( params JsonNode[] indexes ) =>
        CouchbaseSnapshotCapture.IndexStatements( new JsonObject { ["indexes"] = new JsonArray( indexes ) }, ["container"] );

    [TestMethod]
    public void IndexStatements_BuildsADeferredIndex_OnlyWhenItWasBuilt()
    {
        var statements = IndexStatements(
            Index( "b", "CREATE INDEX `b` ON `app`(`x`) WITH {  \"defer_build\":true }", "Created" ),
            Index( "a", "CREATE INDEX `a` ON `app`(`x`) WITH {  \"defer_build\":true }", "Ready" ),
            Index( "c", "CREATE INDEX `c` ON `app`.`s`.`c`(`x`)", "Ready", scope: "s", collection: "c" ),
            Index( "c", "CREATE INDEX `c` ON `app`.`s`.`c`(`x`)", "Ready", scope: "s", collection: "c" ), // a replica
            Index( "#primary", "CREATE PRIMARY INDEX `#primary` ON `app`.`_system`.`_query`", "Ready", scope: "_system", collection: "_query" ),
            Index( "d", "CREATE INDEX `d` ON `container`(`x`)", "Ready", bucket: "container" ) );

        statements.Should().Equal(
            "CREATE INDEX `a` ON `app`(`x`) WITH {  \"defer_build\":true }",
            "CREATE INDEX `b` ON `app`(`x`) WITH {  \"defer_build\":true }",
            "CREATE INDEX `c` ON `app`.`s`.`c`(`x`)",
            "BUILD INDEX ON `app`(`a`)" );
    }

    [TestMethod]
    public void IndexStatements_WhileAnIndexIsBuilding_IsNotReady() =>
        IndexStatements( Index( "a", "CREATE INDEX `a` ON `app`(`x`)", "Building" ) ).Should().BeNull();

    // The names have the form that the capture asks the query service for.
    [TestMethod]
    public void IndexNames_NameTheIndexesOfTheMigrations()
    {
        var status = new JsonObject
        {
            ["indexes"] = new JsonArray(
                Index( "a", "CREATE INDEX `a` ON `app`(`x`)", "Ready" ),
                Index( "a", "CREATE INDEX `a` ON `app`.`s`.`c`(`x`)", "Building", scope: "s", collection: "c" ),
                Index( "#primary", "CREATE PRIMARY INDEX `#primary` ON `app`.`_system`.`_query`", "Ready", scope: "_system", collection: "_query" ),
                Index( "d", "CREATE INDEX `d` ON `container`(`x`)", "Ready", bucket: "container" ) )
        };

        CouchbaseSnapshotCapture.IndexNames( status, ["container"] ).Should().BeEquivalentTo( "app/_default/_default/a", "app/s/c/a" );
        CouchbaseSnapshotCapture.IndexNames( new JsonObject { ["indexes"] = new JsonArray() }, [] ).Should().BeEmpty();
    }

    // Every setting has to survive the way back through the parser of the migration runner.
    [TestMethod]
    public void CreateBucket_KeepsEverySetting()
    {
        var settings = new BucketSettings
        {
            Name = "my-app",
            BucketType = BucketType.Couchbase,
            RamQuotaMB = 1024,
            FlushEnabled = true,
            NumReplicas = 2,
            EvictionPolicy = EvictionPolicyType.FullEviction,
            DurabilityMinimumLevel = DurabilityLevel.PersistToMajority,
            ConflictResolutionType = ConflictResolutionType.Timestamp,
            CompressionMode = CompressionMode.Active,
            StorageBackend = StorageBackend.Magma,
            MaxTtl = 60,
            ReplicaIndexes = true
        };

        var statement = CouchbaseBucketSettings.ToStatement( settings );
        var item = new StatementParser().ParseScript( SquashSnapshot.ToScript( [statement] ) ).Should().ContainSingle().Subject;

        item.BucketSettings.Should().BeEquivalentTo( settings );
    }

    [TestMethod]
    public void CreateBucket_LeavesOutTheDefaults() =>
        CouchbaseBucketSettings.ToStatement( new BucketSettings { Name = "app", BucketType = BucketType.Couchbase, RamQuotaMB = 100 } )
            .Should().Be( "CREATE BUCKET `app` TYPE COUCHBASE RAMQUOTA 100" );

    // ---- CaptureAsync guard rails ------------------------------------------

    [TestMethod]
    public async Task CaptureAsync_NullArguments_Throw()
    {
        Func<Task> noCluster = () => CouchbaseSnapshotCapture.CaptureAsync( null, Substitute.For<ICouchbaseRestApiService>(), [] );
        await noCluster.Should().ThrowAsync<ArgumentNullException>().WithParameterName( "cluster" );

        Func<Task> noRestApi = () => CouchbaseSnapshotCapture.CaptureAsync( Substitute.For<ICluster>(), null, [] );
        await noRestApi.Should().ThrowAsync<ArgumentNullException>().WithParameterName( "restApi" );
    }

    // ---- Strategy guard rails ----------------------------------------------

    private static CouchbaseSquashGenerationContext MakeContext(
        Action<SnapshotCaptureRequest> captureCallback = null )
    {
        var cluster = Substitute.For<ICluster>();
        var restApi = Substitute.For<ICouchbaseRestApiService>();

        return new CouchbaseSquashGenerationContext(
            squashName: "Squash_2000",
            squashVersion: 2000,
            cluster: cluster,
            restApi: restApi,
            bucketName: "myapp",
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
        var strategy = new HybridStrategy();

        var result = await strategy.GenerateAsync(
            context: null,
            descriptors: MakeDescriptors( 1000 ),
            options: new SquashGenerationOptions() );

        result.Should().BeOfType<SquashGenerationResult.Failed>()
            .Which.Detail.Should().Contain( "CouchbaseSquashGenerationContext" );
    }

    [TestMethod]
    public async Task GenerateAsync_EmptyDescriptors_ReturnsFailed()
    {
        var strategy = new HybridStrategy();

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
        var cluster = Substitute.For<ICluster>();
        var restApi = Substitute.For<ICouchbaseRestApiService>();
        Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> capture =
            ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( [] ) );

        Action emptyName = () => new CouchbaseSquashGenerationContext( "", 1, cluster, restApi, "myapp", capture );
        emptyName.Should().Throw<ArgumentException>().WithParameterName( "squashName" );

        Action zeroVersion = () => new CouchbaseSquashGenerationContext( "n", 0, cluster, restApi, "myapp", capture );
        zeroVersion.Should().Throw<ArgumentException>().WithParameterName( "squashVersion" );

        Action emptyBucket = () => new CouchbaseSquashGenerationContext( "n", 1, cluster, restApi, "", capture );
        emptyBucket.Should().Throw<ArgumentException>().WithParameterName( "bucketName" );

        Action nullCluster = () => new CouchbaseSquashGenerationContext( "n", 1, null, restApi, "myapp", capture );
        nullCluster.Should().Throw<ArgumentNullException>().WithParameterName( "cluster" );

        Action nullRestApi = () => new CouchbaseSquashGenerationContext( "n", 1, cluster, null, "myapp", capture );
        nullRestApi.Should().Throw<ArgumentNullException>().WithParameterName( "restApi" );

        Action nullCapture = () => new CouchbaseSquashGenerationContext( "n", 1, cluster, restApi, "myapp", null );
        nullCapture.Should().Throw<ArgumentNullException>().WithParameterName( "captureSnapshotAsync" );
    }

    [TestMethod]
    public void Context_ExposesConstructorArguments()
    {
        var ctx = MakeContext();
        ctx.SquashName.Should().Be( "Squash_2000" );
        ctx.SquashVersion.Should().Be( 2000 );
        ctx.BucketName.Should().Be( "myapp" );
    }

    // ---- Source-scan refusal gate (Task 4.7) -------------------------------

    [TestMethod]
    public async Task GenerateAsync_SourceScanFindsUnannotated_ReturnsFailedWithDiagnostic()
    {
        var tempRoot = Path.Combine( Path.GetTempPath(), "couchbase-scanner-" + Guid.NewGuid().ToString( "N" ) );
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
                        await collection.UpsertAsync("u1", new { name = "alpha" });
                    }
                }
                """ );

            var strategy = new HybridStrategy()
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
        var tempRoot = Path.Combine( Path.GetTempPath(), "couchbase-scanner-" + Guid.NewGuid().ToString( "N" ) );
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
                        await collection.UpsertAsync("u1", new { name = "alpha" });
                    }
                }
                """ );

            var strategy = new HybridStrategy()
            {
                MigrationSourceRoot = tempRoot
            };

            var result = await strategy.GenerateAsync(
                context: MakeContext(),
                descriptors: MakeDescriptors( 2000 ),
                options: new SquashGenerationOptions() );

            // Scan gate passes; topology capture fails against the
            // substitute cluster/restApi. Diagnostic must NOT mention
            // ADR-0019 A5.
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
