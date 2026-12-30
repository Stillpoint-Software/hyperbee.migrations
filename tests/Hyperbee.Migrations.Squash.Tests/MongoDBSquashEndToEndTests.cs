using FluentAssertions;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MongoDB.Parsers;
using Hyperbee.Migrations.Providers.MongoDB.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MongoDB.Bson;
using MongoDB.Driver;
using NSubstitute;

namespace Hyperbee.Migrations.Squash.Tests;

// The strategy's guard rails and the statements that a snapshot is made of. The integration tests
// generate a squash and run it on a real server.

[TestClass]
public class MongoDBSquashEndToEndTests
{
    // ---- snapshot statements -------------------------------------------------

    // Everything here has to survive the way back through the parser of the migration runner.
    [TestMethod]
    public void CreateCollection_KeepsEveryOption()
    {
        var entry = BsonDocument.Parse( """
            {
              "name": "us`ers; -- //", "type": "collection",
              "options": { "validator": { "v": { "$gt": { "$numberLong": "5" } }, "ns": "a;b // c -- d /* e" }, "capped": true, "size": 4096 },
              "info": { "readOnly": false, "uuid": 1 },
              "idIndex": { "v": 2, "key": { "_id": 1 }, "name": "_id_" }
            }
            """ );

        var item = Parse( MongoDBSnapshotCapture.CreateCollection( "my-app", entry ) );

        item.DatabaseName.Should().Be( "my-app" );
        BsonDocument.Parse( item.Expression ).Should().Equal( BsonDocument.Parse( """
            {
              "create": "us`ers; -- //",
              "validator": { "v": { "$gt": { "$numberLong": "5" } }, "ns": "a;b // c -- d /* e" }, "capped": true, "size": 4096
            }
            """ ) );
    }

    [TestMethod]
    public void CreateIndex_KeepsTheKeyOrder_AndDropsTheFormatVersion()
    {
        var index = BsonDocument.Parse( """
            { "v": 2, "key": { "b": 1, "a": -1 }, "name": "ix", "ns": "app.users", "partialFilterExpression": { "v": 1 } }
            """ );

        var item = Parse( MongoDBSnapshotCapture.CreateIndex( "app", "users", index ) );

        BsonDocument.Parse( item.Expression ).Should().Equal( BsonDocument.Parse( """
            { "createIndexes": "users", "indexes": [ { "key": { "b": 1, "a": -1 }, "name": "ix", "partialFilterExpression": { "v": 1 } } ] }
            """ ) );
    }

    private static MongoStatementItem Parse( string statement )
    {
        var item = new MongoStatementParser().ParseScript( SquashSnapshot.ToScript( [statement] ) ).Should().ContainSingle().Subject;
        item.StatementType.Should().Be( MongoStatementType.RunCommand );
        return item;
    }

    // ---- Strategy guard rails ----------------------------------------------

    private static MongoDBSquashGenerationContext MakeContext(
        Action<SnapshotCaptureRequest> captureCallback = null )
    {
        var client = Substitute.For<IMongoClient>();

        return new MongoDBSquashGenerationContext(
            squashName: "Squash_2000",
            squashVersion: 2000,
            client: client,
            databaseName: "appdb",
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
        var strategy = new IntrospectionSnapshotStrategy();

        var result = await strategy.GenerateAsync(
            context: null,
            descriptors: MakeDescriptors( 1000 ),
            options: new SquashGenerationOptions() );

        result.Should().BeOfType<SquashGenerationResult.Failed>()
            .Which.Detail.Should().Contain( "MongoDBSquashGenerationContext" );
    }

    [TestMethod]
    public async Task GenerateAsync_EmptyDescriptors_ReturnsFailed()
    {
        var strategy = new IntrospectionSnapshotStrategy();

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
        var client = Substitute.For<IMongoClient>();
        Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> capture =
            ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( [] ) );

        Action emptyName = () => new MongoDBSquashGenerationContext( "", 1, client, "appdb", capture );
        emptyName.Should().Throw<ArgumentException>().WithParameterName( "squashName" );

        Action zeroVersion = () => new MongoDBSquashGenerationContext( "n", 0, client, "appdb", capture );
        zeroVersion.Should().Throw<ArgumentException>().WithParameterName( "squashVersion" );

        Action emptyDb = () => new MongoDBSquashGenerationContext( "n", 1, client, "", capture );
        emptyDb.Should().Throw<ArgumentException>().WithParameterName( "databaseName" );

        Action nullClient = () => new MongoDBSquashGenerationContext( "n", 1, null, "appdb", capture );
        nullClient.Should().Throw<ArgumentNullException>().WithParameterName( "client" );

        Action nullCapture = () => new MongoDBSquashGenerationContext( "n", 1, client, "appdb", null );
        nullCapture.Should().Throw<ArgumentNullException>().WithParameterName( "captureSnapshotAsync" );
    }

    [TestMethod]
    public void Context_ExposesConstructorArguments()
    {
        var ctx = MakeContext();
        ctx.SquashName.Should().Be( "Squash_2000" );
        ctx.SquashVersion.Should().Be( 2000 );
        ctx.DatabaseName.Should().Be( "appdb" );
    }

    // ---- Source-scan refusal gate (Task 3.7) -------------------------------

    [TestMethod]
    public async Task GenerateAsync_SourceScanFindsUnannotated_ReturnsFailedWithDiagnostic()
    {
        var tempRoot = Path.Combine( Path.GetTempPath(), "mongodb-scanner-" + Guid.NewGuid().ToString( "N" ) );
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
                        await collection.InsertOneAsync(new User { Id = "u1" });
                    }
                }
                """ );

            var strategy = new IntrospectionSnapshotStrategy()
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
        var tempRoot = Path.Combine( Path.GetTempPath(), "mongodb-scanner-" + Guid.NewGuid().ToString( "N" ) );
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
                        await collection.InsertOneAsync(new User { Id = "u1" });
                    }
                }
                """ );

            var strategy = new IntrospectionSnapshotStrategy()
            {
                MigrationSourceRoot = tempRoot
            };

            var result = await strategy.GenerateAsync(
                context: MakeContext(),
                descriptors: MakeDescriptors( 2000 ),
                options: new SquashGenerationOptions() );

            // Scan gate passes; topology capture fails against the
            // substitute client. Diagnostic must NOT mention ADR-0019 A5.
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
