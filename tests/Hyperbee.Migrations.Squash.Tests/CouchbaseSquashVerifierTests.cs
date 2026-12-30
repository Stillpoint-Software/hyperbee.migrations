using Couchbase;
using FluentAssertions;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Hyperbee.Migrations.Providers.Couchbase.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class CouchbaseSquashVerifierTests
{
    private static readonly string[] Snapshot = ["create bucket", "create index idx_email"];
    private static readonly string[] DivergentSnapshot = ["create bucket", "create index idx_phone"];

    private static CouchbaseTopologySignature SyntheticTopology() => new()
    {
        ServerMajor = 7,
        ServerMinor = 2,
        Edition = "Enterprise",
        Services = new[] { "kv", "n1ql", "index" },
        BucketName = "myapp",
        BucketType = "membase",
        StorageBackend = "couchstore",
        ReplicaCount = 1,
        MemoryQuotaMB = 256
    };

    private static CouchbaseSquashGenerationContext MakeContext( string[] statements = null )
    {
        var cluster = Substitute.For<ICluster>();
        var restApi = Substitute.For<ICouchbaseRestApiService>();

        return new CouchbaseSquashGenerationContext(
            squashName: "Squash_2000",
            squashVersion: 2000,
            cluster: cluster,
            restApi: restApi,
            bucketName: "myapp",
            captureSnapshotAsync: ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( statements ?? Snapshot ) ) );
    }

    private static SquashGenerationResult.Generated MakeGenerated(
        string content = "{}",
        long[] replaces = null )
    {
        return new SquashGenerationResult.Generated(
            Content: content,
            Kind: ContentKind.SqlText,
            Encoding: ContentEncoding.Utf8,
            Replaces: replaces ?? new long[] { 1000, 2000 },
            Diagnostics: Array.Empty<string>(),
            Topology: SyntheticTopology() );
    }

    [TestMethod]
    public async Task VerifyAsync_MissingCaptureDelegate_ReturnsFailed()
    {
        var verifier = new CouchbaseSquashVerifier();

        var result = await verifier.VerifyAsync( MakeContext(), MakeGenerated() );

        result.Should().BeOfType<VerificationResult.Failed>()
            .Which.Detail.Should().Contain( "CaptureFromGeneratedAsync" );
    }

    [TestMethod]
    public async Task VerifyAsync_NullGenerated_ReturnsFailed()
    {
        var verifier = new CouchbaseSquashVerifier()
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( Snapshot ) )
        };

        var result = await verifier.VerifyAsync( MakeContext(), generated: null );

        result.Should().BeOfType<VerificationResult.Failed>()
            .Which.Detail.Should().Contain( "non-null Generated" );
    }

    [TestMethod]
    public async Task VerifyAsync_EmptyReplaces_ReturnsFailed()
    {
        var verifier = new CouchbaseSquashVerifier()
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( Snapshot ) )
        };

        var result = await verifier.VerifyAsync( MakeContext(), MakeGenerated( replaces: Array.Empty<long>() ) );

        result.Should().BeOfType<VerificationResult.Failed>()
            .Which.Detail.Should().Contain( "Replaces is empty" );
    }

    [TestMethod]
    public async Task VerifyAsync_MatchingSnapshots_ReturnsSuccess()
    {
        var verifier = new CouchbaseSquashVerifier()
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( Snapshot ) )
        };

        var result = await verifier.VerifyAsync( MakeContext( Snapshot ), MakeGenerated() );

        result.Should().BeOfType<VerificationResult.Success>();
        var success = (VerificationResult.Success) result;
        success.Topology.Should().BeAssignableTo<CouchbaseTopologySignature>();
        success.Elapsed.Should().BeGreaterThanOrEqualTo( TimeSpan.Zero );
    }

    [TestMethod]
    public async Task VerifyAsync_DivergentSnapshots_ReturnsFailedWithDiff()
    {
        var verifier = new CouchbaseSquashVerifier()
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( new SnapshotCaptureResult( DivergentSnapshot ) )
        };

        var result = await verifier.VerifyAsync( MakeContext( Snapshot ), MakeGenerated() );

        result.Should().BeOfType<VerificationResult.Failed>();
        var failed = (VerificationResult.Failed) result;
        failed.Detail.Should().Contain( "verification failed" );
        failed.DiffSummary.Should().NotBeNullOrWhiteSpace();
        failed.DiffSummary.Should().Contain( "snapshot A" ).And.Contain( "snapshot B" );
        failed.DiffSummary.Should().Contain( "idx_email" ).And.Contain( "idx_phone" );
    }

    [TestMethod]
    public async Task VerifyAsync_CaptureThrows_ReturnsFailedWithCause()
    {
        var verifier = new CouchbaseSquashVerifier()
        {
            CaptureFromGeneratedAsync = ( _, _ ) => throw new InvalidOperationException( "container exploded" )
        };

        var result = await verifier.VerifyAsync( MakeContext( Snapshot ), MakeGenerated() );

        result.Should().BeOfType<VerificationResult.Failed>();
        var failed = (VerificationResult.Failed) result;
        failed.Detail.Should().Contain( "container exploded" );
        failed.Cause.Should().BeOfType<InvalidOperationException>();
    }

    [TestMethod]
    public async Task VerifyAsync_CancellationPropagates()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var verifier = new CouchbaseSquashVerifier()
        {
            CaptureFromGeneratedAsync = ( _, ct ) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult( new SnapshotCaptureResult( Snapshot ) );
            }
        };

        var ctx = new CouchbaseSquashGenerationContext(
            squashName: "Squash_2000",
            squashVersion: 2000,
            cluster: Substitute.For<ICluster>(),
            restApi: Substitute.For<ICouchbaseRestApiService>(),
            bucketName: "myapp",
            captureSnapshotAsync: ( _, ct ) =>
            {
                ct.ThrowIfCancellationRequested();
                return Task.FromResult( new SnapshotCaptureResult( Snapshot ) );
            } );

        Func<Task> act = async () => await verifier.VerifyAsync( ctx, MakeGenerated(), cts.Token );
        await act.Should().ThrowAsync<OperationCanceledException>();
    }

    [TestMethod]
    public void SummarizeDiff_TruncatesLargeDeltas()
    {
        var aLines = string.Join( '\n', Enumerable.Range( 0, 50 ).Select( i => $"A_LINE_{i}" ) );
        var bLines = string.Join( '\n', Enumerable.Range( 0, 50 ).Select( i => $"B_LINE_{i}" ) );

        var summary = CouchbaseSquashVerifier.SummarizeDiff( aLines, bLines );

        summary.Should().Contain( "only in snapshot A" );
        summary.Should().Contain( "only in snapshot B" );
        summary.Should().Contain( "truncated" );
    }
}
