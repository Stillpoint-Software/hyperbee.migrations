namespace Hyperbee.Migrations.Squash;

/// <summary>Outcome of a verification round.</summary>
public abstract record VerificationResult
{
    public sealed record Success( ITopologySignature Topology, TimeSpan Elapsed ) : VerificationResult;
    public sealed record Failed( string Detail, string DiffSummary, Exception Cause = null ) : VerificationResult;
}
