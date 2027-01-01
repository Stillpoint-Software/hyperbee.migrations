#nullable enable
using OpenSearch.Client;

namespace Hyperbee.Migrations.Providers.OpenSearch.Squash;

/// <summary>
/// OpenSearch-specific squash generation context. Carries the live cluster
/// handle plus a delegate-injected snapshot capture mechanism.
/// </summary>
/// <remarks>
/// The capture is a delegate so that this library does not depend on Testcontainers. It starts a new
/// cluster, applies the migrations up to a version, and reads it with <see cref="OpenSearchSnapshotCapture"/>.
/// </remarks>
public sealed class OpenSearchSquashGenerationContext
{
    public string SquashName { get; }
    public long SquashVersion { get; }

    /// <summary>Live OpenSearch client for the operator's cluster.</summary>
    public IOpenSearchClient Client { get; }

    /// <summary>
    /// Captures a snapshot of an ephemeral OpenSearch cluster after applying
    /// the supplied migration version range. Callers (CLI, test harness)
    /// inject a concrete implementation; production uses Testcontainers
    /// OpenSearch + REST probes (delegated to
    /// <see cref="OpenSearchSnapshotCapture.CaptureAsync"/>).
    /// </summary>
    public Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> CaptureSnapshotAsync { get; }

    public OpenSearchSquashGenerationContext(
        string squashName,
        long squashVersion,
        IOpenSearchClient client,
        Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> captureSnapshotAsync )
    {
        if ( string.IsNullOrWhiteSpace( squashName ) )
            throw new ArgumentException( "squashName is required.", nameof( squashName ) );
        if ( squashVersion <= 0 )
            throw new ArgumentException( "squashVersion must be positive.", nameof( squashVersion ) );

        SquashName = squashName;
        SquashVersion = squashVersion;
        Client = client ?? throw new ArgumentNullException( nameof( client ) );
        CaptureSnapshotAsync = captureSnapshotAsync ?? throw new ArgumentNullException( nameof( captureSnapshotAsync ) );
    }
}

/// <summary>
/// Inputs for a single snapshot capture round. Identifies the version range
/// to apply (inclusive) and the topology the ephemeral cluster must match.
/// </summary>
public sealed record SnapshotCaptureRequest(
    string Label,
    long UpToVersion,
    OpenSearchTopologySignature RequiredTopology );

/// <summary>The structure of a cluster, as statements the resource runner can run.</summary>
public sealed record SnapshotCaptureResult( IReadOnlyList<string> Statements );
