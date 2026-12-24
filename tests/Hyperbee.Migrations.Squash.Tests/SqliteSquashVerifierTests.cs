using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Providers.Sqlite.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class SqliteSquashVerifierTests
{
    private static readonly SquashGenerationResult.Generated Generated = new(
        "", ContentKind.SqlText, ContentEncoding.Utf8, [1L], [], new SqliteTopologySignature() );

    private static SqliteSchemaSnapshot Snapshot( params string[] tables ) => new()
    {
        Objects = tables.Select( t => new SqliteSchemaObject( "table", t, $"CREATE TABLE {t} (id INTEGER)" ) ).ToArray()
    };

    private static Task<VerificationResult> VerifyAsync( SqliteSchemaSnapshot original, SqliteSchemaSnapshot squashed )
    {
        var context = new SqliteSquashGenerationContext(
            "Squash", 1, new SqliteConnectionFactory( "Data Source=unused.db" ), ( _, _ ) => Task.FromResult( original ) );

        return new SqliteSquashVerifier( new SqliteSnapshotCanonicalizer() )
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( squashed )
        }.VerifyAsync( context, Generated );
    }

    [TestMethod]
    public async Task Verify_SameSchema_SucceedsWhateverTheCreationOrder()
    {
        (await VerifyAsync( Snapshot( "a", "b" ), Snapshot( "b", "a" ) )).Should().BeOfType<VerificationResult.Success>();
    }

    [TestMethod]
    public async Task Verify_DifferentSchema_FailsAndShowsBothSides()
    {
        var result = await VerifyAsync( Snapshot( "a", "b" ), Snapshot( "a", "c" ) );

        var failed = result.Should().BeOfType<VerificationResult.Failed>().Subject;
        failed.DiffSummary.Should().Contain( "- CREATE TABLE b" ).And.Contain( "+ CREATE TABLE c" ).And.NotContain( "TABLE a" );
    }

    [TestMethod]
    public async Task Verify_DifferentCounterOrHeaderValue_Fails()
    {
        var original = Snapshot( "a" );

        (await VerifyAsync( original, original with { UserVersion = 2 } )).Should().BeOfType<VerificationResult.Failed>();
        (await VerifyAsync( original, original with { ApplicationId = 2 } )).Should().BeOfType<VerificationResult.Failed>();
        (await VerifyAsync( original, original with { Sequences = new Dictionary<string, long> { ["a"] = 9 } } ))
            .Should().BeOfType<VerificationResult.Failed>();
    }

    [TestMethod]
    public async Task Verify_WithoutACapture_SaysWhatIsMissing()
    {
        var context = new SqliteSquashGenerationContext(
            "Squash", 1, new SqliteConnectionFactory( "Data Source=unused.db" ), ( _, _ ) => Task.FromResult( Snapshot() ) );

        var result = await new SqliteSquashVerifier( new SqliteSnapshotCanonicalizer() ).VerifyAsync( context, Generated );

        result.Should().BeOfType<VerificationResult.Failed>().Which.Detail.Should().Contain( "CaptureFromGeneratedAsync" );
    }
}
