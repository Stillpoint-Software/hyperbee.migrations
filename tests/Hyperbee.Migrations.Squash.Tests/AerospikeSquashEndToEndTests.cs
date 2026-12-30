using FluentAssertions;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Aerospike.Parsers;
using Hyperbee.Migrations.Providers.Aerospike.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;

namespace Hyperbee.Migrations.Squash.Tests;

// The strategy's guard rails and the statements that a snapshot is made of. The integration tests
// generate a squash and run it on a real cluster.

[TestClass]
public class AerospikeSquashEndToEndTests
{
    // ---- snapshot statements -------------------------------------------------

    // Everything here has to survive the way back through the parser of the migration runner.
    [TestMethod]
    [DataRow( "string", AerospikeIndexType.String )]
    [DataRow( "NUMERIC", AerospikeIndexType.Numeric )]
    [DataRow( "geo2dsphere", AerospikeIndexType.Geo2DSphere )]
    public void IndexStatements_AreReadByTheRunner( string type, AerospikeIndexType expected )
    {
        var statements = AerospikeSnapshotCapture.IndexStatements(
            $"ns=my-ns:indexname=ix.a b:set=users:bin=home loc:type={type}:indextype=default:context=null:exp=null:state=RW" );

        var item = new AerospikeStatementParser().ParseScript( SquashSnapshot.ToScript( statements ) ).Should().ContainSingle().Subject;

        (item.StatementType, item.Namespace, item.SetName, item.IndexName, item.BinName, item.IndexType, item.WaitReady)
            .Should().Be( (AerospikeStatementType.CreateIndex, "my-ns", "users", "ix.a b", "home loc", expected, true) );
    }

    [TestMethod]
    [DataRow( "set=null:bin=a:type=string:indextype=default:context=null" )]
    [DataRow( "set=s:bin=a:type=string:indextype=list:context=null" )]
    [DataRow( "set=s:bin=a:type=blob:indextype=default:context=null" )]
    [DataRow( "set=s:bin=a:type=string:indextype=default:context=[mapkey(<string#3>)]" )]
    [DataRow( "set=s:bin=null:type=string:indextype=default:context=null:exp=kxECow==" )]
    public void IndexStatements_ReportAnIndexThatHasNoStatement( string index ) =>
        AerospikeSnapshotCapture.IndexStatements( $"ns=test:indexname=ix:{index}:state=RW" )
            .Should().ContainSingle().Which.Should().StartWith( AerospikeSnapshotCapture.Unsupported + "index `ix`" ).And.NotContain( "state" );

    [TestMethod]
    public void IndexStatements_ReadEveryEntry_AndNoneFromAnEmptyAnswer()
    {
        AerospikeSnapshotCapture.IndexStatements( "" ).Should().BeEmpty();
        AerospikeSnapshotCapture.IndexStatements( "ns=t:indexname=a:set=s:bin=x:type=string;ns=t:indexname=b:set=s:bin=y:type=numeric;" )
            .Should().Equal( "CREATE INDEX WAIT `a` ON `t`.`s` (`x`) STRING", "CREATE INDEX WAIT `b` ON `t`.`s` (`y`) NUMERIC" );
    }

    [TestMethod]
    public void UdfEntries_NameTheModuleAndItsContent()
    {
        AerospikeSnapshotCapture.UdfEntries( "" ).Should().BeEmpty();
        AerospikeSnapshotCapture.UdfEntries( "filename=b.lua,hash=2,type=LUA;filename=a.lua,hash=1,type=LUA;" )
            .Should().Equal( AerospikeSnapshotCapture.Unsupported + "UDF module a.lua 1", AerospikeSnapshotCapture.Unsupported + "UDF module b.lua 2" );
    }

    // ---- Strategy guard rails ----------------------------------------------

    private static AerospikeSquashGenerationContext MakeContext(
        Action<SnapshotCaptureRequest> captureCallback = null )
    {
        var client = Substitute.For<Aerospike.Client.IAerospikeClient>();

        return new AerospikeSquashGenerationContext(
            squashName: "Squash_2000",
            squashVersion: 2000,
            client: client,
            @namespace: "test",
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
        var strategy = new InfoSnapshotStrategy();

        var result = await strategy.GenerateAsync(
            context: null,
            descriptors: MakeDescriptors( 1000 ),
            options: new SquashGenerationOptions() );

        result.Should().BeOfType<SquashGenerationResult.Failed>()
            .Which.Detail.Should().Contain( "AerospikeSquashGenerationContext" );
    }

    [TestMethod]
    public async Task GenerateAsync_EmptyDescriptors_ReturnsFailed()
    {
        var strategy = new InfoSnapshotStrategy();

        var result = await strategy.GenerateAsync(
            context: MakeContext(),
            descriptors: Array.Empty<MigrationDescriptor>(),
            options: new SquashGenerationOptions() );

        result.Should().BeOfType<SquashGenerationResult.Failed>()
            .Which.Detail.Should().Contain( "No migrations supplied" );
    }

    [TestMethod]
    public void Context_RequiresAllFields()
    {
        var client = Substitute.For<Aerospike.Client.IAerospikeClient>();
        Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> capture =
            ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( [] ) );

        Action emptyName = () => new AerospikeSquashGenerationContext( "", 1, client, "test", capture );
        emptyName.Should().Throw<ArgumentException>().WithParameterName( "squashName" );

        Action zeroVersion = () => new AerospikeSquashGenerationContext( "n", 0, client, "test", capture );
        zeroVersion.Should().Throw<ArgumentException>().WithParameterName( "squashVersion" );

        Action emptyNs = () => new AerospikeSquashGenerationContext( "n", 1, client, "", capture );
        emptyNs.Should().Throw<ArgumentException>().WithParameterName( "namespace" );

        Action nullClient = () => new AerospikeSquashGenerationContext( "n", 1, null, "test", capture );
        nullClient.Should().Throw<ArgumentNullException>().WithParameterName( "client" );

        Action nullCapture = () => new AerospikeSquashGenerationContext( "n", 1, client, "test", null );
        nullCapture.Should().Throw<ArgumentNullException>().WithParameterName( "captureSnapshotAsync" );
    }

    [TestMethod]
    public void Context_ExposesConstructorArguments()
    {
        var client = Substitute.For<Aerospike.Client.IAerospikeClient>();
        var ctx = new AerospikeSquashGenerationContext( "n", 1, client, "test",
            ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( [] ) ) );

        ctx.SquashName.Should().Be( "n" );
        ctx.SquashVersion.Should().Be( 1 );
        ctx.Namespace.Should().Be( "test" );
    }

    [TestMethod]
    public async Task GenerateAsync_SourceScanFindsUnannotated_ReturnsFailedWithDiagnostic()
    {
        // Write a tiny source tree containing one unannotated data-op migration.
        // The scanner gate must refuse before topology capture.
        var tempRoot = Path.Combine( Path.GetTempPath(), "aerospike-scanner-" + Guid.NewGuid().ToString( "N" ) );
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
                        await _client.Put(null, ct, new Key("test", "users", "u1"), new Bin("name", "alice"));
                    }
                }
                """ );

            var strategy = new InfoSnapshotStrategy()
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
        var tempRoot = Path.Combine( Path.GetTempPath(), "aerospike-scanner-" + Guid.NewGuid().ToString( "N" ) );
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
                        await _client.Put(null, ct, new Key("test", "users", "u1"), new Bin("name", "alice"));
                    }
                }
                """ );

            var strategy = new InfoSnapshotStrategy()
            {
                MigrationSourceRoot = tempRoot
            };

            var result = await strategy.GenerateAsync(
                context: MakeContext(),
                descriptors: MakeDescriptors( 2000 ),
                options: new SquashGenerationOptions() );

            // The scan gate passes; the strategy continues to topology capture,
            // which fails against the substitute client. Diagnostic must NOT
            // mention ADR-0019 A5 (that's the scan refusal text).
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
