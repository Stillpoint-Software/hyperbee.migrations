#nullable enable
using System.Diagnostics;
using System.Text;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.OpenSearch.Squash;

/// <summary>
/// Proves that the generated squash leaves a new cluster with the same structure as the migrations
/// it replaces (per ADR-0019).
/// </summary>
/// <remarks>
/// Both clusters are built by <see cref="OpenSearchSquashGenerationContext.CaptureSnapshotAsync"/>
/// and <see cref="CaptureFromGeneratedAsync"/>; the verifier only compares.
/// </remarks>
public sealed class OpenSearchSquashVerifier
{
    /// <summary>
    /// Applies the migrations before the range and then the squash to a new cluster, and reads it.
    /// </summary>
    public Func<SquashGenerationResult.Generated, CancellationToken, Task<SnapshotCaptureResult>>? CaptureFromGeneratedAsync { get; init; }

    public async Task<VerificationResult> VerifyAsync(
        OpenSearchSquashGenerationContext context,
        SquashGenerationResult.Generated generated,
        CancellationToken cancellationToken = default )
    {
        if ( context == null )
            return new VerificationResult.Failed(
                "OpenSearchSquashVerifier requires a OpenSearchSquashGenerationContext.",
                DiffSummary: "" );

        if ( CaptureFromGeneratedAsync == null )
            return new VerificationResult.Failed(
                Detail:
                    "OpenSearchSquashVerifier requires CaptureFromGeneratedAsync to be wired by the caller. " +
                    "OpenSearchSquashProvider wires a Testcontainers cluster.",
                DiffSummary: "" );

        if ( generated == null )
            return new VerificationResult.Failed(
                Detail: "OpenSearchSquashVerifier requires a non-null Generated result.",
                DiffSummary: "" );

        if ( generated.Replaces == null || generated.Replaces.Count == 0 )
            return new VerificationResult.Failed(
                Detail: "Generated.Replaces is empty; cannot determine the upper-bound version to verify against.",
                DiffSummary: "" );

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var topology = (OpenSearchTopologySignature) generated.Topology;
            var upperBound = generated.Replaces[^1];

            // Capture A: re-apply the historical migration range up to the
            // squash's upper bound against a fresh ephemeral cluster.
            var snapshotA = await context.CaptureSnapshotAsync(
                new SnapshotCaptureRequest(
                    Label: "verifier-snapshot-A",
                    UpToVersion: upperBound,
                    RequiredTopology: topology ),
                cancellationToken ).ConfigureAwait( false );

            // Capture B: apply the GENERATED squash to a fresh container,
            // then capture its post-apply snapshot.
            var snapshotB = await CaptureFromGeneratedAsync( generated, cancellationToken ).ConfigureAwait( false );

            var canonA = SquashSnapshot.ToScript( snapshotA.Statements );
            var canonB = SquashSnapshot.ToScript( snapshotB.Statements );

            stopwatch.Stop();

            if ( string.Equals( canonA, canonB, StringComparison.Ordinal ) )
                return new VerificationResult.Success( topology, stopwatch.Elapsed );

            var diff = SummarizeDiff( canonA, canonB );
            return new VerificationResult.Failed(
                Detail:
                    "Squash verification failed: snapshot from re-applying historical migrations does NOT byte-equal " +
                    "snapshot from applying the generated squash. The generated squash and the historical sequence are not equivalent. " +
                    "Inspect the diff summary.",
                DiffSummary: diff );
        }
        catch ( OperationCanceledException )
        {
            throw;
        }
        catch ( Exception ex )
        {
            return new VerificationResult.Failed(
                Detail: $"OpenSearchSquashVerifier.VerifyAsync threw: {ex.Message}",
                DiffSummary: "",
                Cause: ex );
        }
    }

    /// <summary>
    /// Produce a compact human-readable summary of the line-by-line diff
    /// between two canonical snapshots. Shows the first few lines that differ
    /// in either direction; full diff is too large for log output.
    /// </summary>
    internal static string SummarizeDiff( string canonA, string canonB )
    {
        const int maxLines = 20;

        var aLines = canonA.Split( '\n' );
        var bLines = canonB.Split( '\n' );

        var aSet = new HashSet<string>( aLines, StringComparer.Ordinal );
        var bSet = new HashSet<string>( bLines, StringComparer.Ordinal );

        var onlyInA = aLines.Where( l => !bSet.Contains( l ) ).Take( maxLines ).ToArray();
        var onlyInB = bLines.Where( l => !aSet.Contains( l ) ).Take( maxLines ).ToArray();

        var sb = new StringBuilder();
        sb.AppendLine( $"snapshot A: {aLines.Length} lines, snapshot B: {bLines.Length} lines" );
        sb.AppendLine( "-- only in snapshot A (historical) --" );
        foreach ( var line in onlyInA )
            sb.Append( "  - " ).AppendLine( line );
        if ( onlyInA.Length == maxLines )
            sb.AppendLine( "  ... (truncated)" );

        sb.AppendLine( "-- only in snapshot B (generated squash) --" );
        foreach ( var line in onlyInB )
            sb.Append( "  + " ).AppendLine( line );
        if ( onlyInB.Length == maxLines )
            sb.AppendLine( "  ... (truncated)" );

        return sb.ToString();
    }
}
