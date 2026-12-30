using System.Diagnostics;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Postgres.Squash;

/// <summary>
/// Proves that the generated squash leaves a new database in the same state as the migrations it
/// replaces (per ADR-0019).
/// </summary>
/// <remarks>
/// Both databases are built by <see cref="PostgresSquashGenerationContext.CaptureSnapshotAsync"/>
/// and <see cref="CaptureFromGeneratedAsync"/>; the verifier only compares.
/// </remarks>
public sealed class PostgresSquashVerifier
{
    private readonly PostgresSnapshotCanonicalizer _canonicalizer;

    /// <summary>
    /// Applies the migrations before the range and then the squash to a new database, and reads it.
    /// </summary>
    public Func<SquashGenerationResult.Generated, CancellationToken, Task<SnapshotCaptureResult>> CaptureFromGeneratedAsync { get; init; }

    public PostgresSquashVerifier( PostgresSnapshotCanonicalizer canonicalizer )
    {
        _canonicalizer = canonicalizer ?? throw new ArgumentNullException( nameof( canonicalizer ) );
    }

    public async Task<VerificationResult> VerifyAsync(
        PostgresSquashGenerationContext context,
        SquashGenerationResult.Generated generated,
        CancellationToken cancellationToken = default )
    {
        if ( context == null )
            return new VerificationResult.Failed(
                "PostgresSquashVerifier requires a PostgresSquashGenerationContext.",
                DiffSummary: "" );

        if ( CaptureFromGeneratedAsync == null )
            return new VerificationResult.Failed(
                "PostgresSquashVerifier requires CaptureFromGeneratedAsync to be wired by the caller. " +
                "Production: Testcontainers + docker exec pg_dump. Tests: synthetic capture.",
                DiffSummary: "" );

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var topology = (PostgresTopologySignature) generated.Topology;

            // Capture A: re-apply the historical migration range (snapshot B
            // from the generator's view — historic state at the upper bound).
            var snapshotA = await context.CaptureSnapshotAsync(
                new SnapshotCaptureRequest(
                    Label: "verifier-snapshot-A",
                    UpToVersion: generated.Replaces[^1],
                    RequiredTopology: topology ),
                cancellationToken ).ConfigureAwait( false );

            // Capture B: apply the GENERATED squash to a fresh container.
            var snapshotB = await CaptureFromGeneratedAsync( generated, cancellationToken ).ConfigureAwait( false );

            // Canonicalize both before compare so transient pg_dump
            // differences (preamble, comments) don't false-positive.
            var canonA = _canonicalizer.Canonicalize( snapshotA.DumpText ) + DescribeSequences( snapshotA );
            var canonB = _canonicalizer.Canonicalize( snapshotB.DumpText ) + DescribeSequences( snapshotB );

            stopwatch.Stop();

            if ( string.Equals( canonA, canonB, StringComparison.Ordinal ) )
            {
                return new VerificationResult.Success( topology, stopwatch.Elapsed );
            }

            var diff = SummarizeDiff( canonA, canonB );
            return new VerificationResult.Failed(
                Detail:
                    "Squash verification failed: snapshot from re-applying historical migrations does NOT byte-equal " +
                    "snapshot from applying the generated squash. The generated squash and the historical sequence are not equivalent. " +
                    "Inspect the diff summary; possible causes: classifier missed a statement, canonicalizer normalized differently, " +
                    "or the squash codegen lost a structural object.",
                DiffSummary: diff );
        }
        catch ( OperationCanceledException )
        {
            throw;
        }
        catch ( Exception ex )
        {
            return new VerificationResult.Failed(
                Detail: $"PostgresSquashVerifier.VerifyAsync threw: {ex.Message}",
                DiffSummary: "",
                Cause: ex );
        }
    }

    private static string DescribeSequences( SnapshotCaptureResult snapshot ) =>
        string.Concat( (snapshot.SequenceLastValues ?? new Dictionary<string, long>())
            .OrderBy( sequence => sequence.Key, StringComparer.Ordinal )
            .Select( sequence => $"-- sequence {sequence.Key} is at {sequence.Value}\n" ) );

    /// <summary>
    /// Produce a compact human-readable summary of the line-by-line diff
    /// between two canonical snapshots. Shows the first few lines that differ
    /// in either direction; full diff is too large for log output.
    /// </summary>
    private static string SummarizeDiff( string canonA, string canonB )
    {
        const int maxLines = 20;

        var aLines = canonA.Split( '\n' );
        var bLines = canonB.Split( '\n' );

        var aSet = new HashSet<string>( aLines, StringComparer.Ordinal );
        var bSet = new HashSet<string>( bLines, StringComparer.Ordinal );

        var onlyInA = aLines.Where( l => !bSet.Contains( l ) ).Take( maxLines ).ToArray();
        var onlyInB = bLines.Where( l => !aSet.Contains( l ) ).Take( maxLines ).ToArray();

        var sb = new System.Text.StringBuilder();
        sb.AppendLine( $"snapshot A: {aLines.Length} lines, snapshot B: {bLines.Length} lines" );
        sb.AppendLine( "-- only in snapshot A (historical) --" );
        foreach ( var line in onlyInA ) sb.Append( "  - " ).AppendLine( line );
        if ( onlyInA.Length == maxLines )
            sb.AppendLine( "  ... (truncated)" );

        sb.AppendLine( "-- only in snapshot B (generated squash) --" );
        foreach ( var line in onlyInB ) sb.Append( "  + " ).AppendLine( line );
        if ( onlyInB.Length == maxLines )
            sb.AppendLine( "  ... (truncated)" );

        return sb.ToString();
    }
}
