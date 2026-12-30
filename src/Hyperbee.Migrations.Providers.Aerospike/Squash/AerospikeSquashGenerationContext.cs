using Aerospike.Client;

namespace Hyperbee.Migrations.Providers.Aerospike.Squash;

/// <summary>
/// Aerospike-specific squash generation context. Carries the live client
/// (used for topology capture from the operator's cluster) plus a
/// delegate-injected snapshot capture mechanism.
/// </summary>
/// <remarks>
/// The capture is a delegate so that this library does not depend on Testcontainers. It starts a new
/// cluster, applies the migrations up to a version, and reads it with <see cref="AerospikeSnapshotCapture"/>.
/// </remarks>
public sealed class AerospikeSquashGenerationContext
{
    public string SquashName { get; }
    public long SquashVersion { get; }

    /// <summary>Live Aerospike client for the operator's cluster.</summary>
    public IAerospikeClient Client { get; }

    /// <summary>Namespace scope for the squash (drives topology capture).</summary>
    public string Namespace { get; }

    /// <summary>
    /// Captures a snapshot of an ephemeral Aerospike cluster after applying
    /// the supplied migration version range. Callers (CLI, test harness)
    /// inject a concrete implementation.
    /// </summary>
    public Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> CaptureSnapshotAsync { get; }

    public AerospikeSquashGenerationContext(
        string squashName,
        long squashVersion,
        IAerospikeClient client,
        string @namespace,
        Func<SnapshotCaptureRequest, CancellationToken, Task<SnapshotCaptureResult>> captureSnapshotAsync )
    {
        if ( string.IsNullOrWhiteSpace( squashName ) )
            throw new ArgumentException( "squashName is required.", nameof( squashName ) );
        if ( squashVersion <= 0 )
            throw new ArgumentException( "squashVersion must be positive.", nameof( squashVersion ) );
        if ( string.IsNullOrWhiteSpace( @namespace ) )
            throw new ArgumentException( "namespace is required.", nameof( @namespace ) );

        SquashName = squashName;
        SquashVersion = squashVersion;
        Client = client ?? throw new ArgumentNullException( nameof( client ) );
        Namespace = @namespace;
        CaptureSnapshotAsync = captureSnapshotAsync ?? throw new ArgumentNullException( nameof( captureSnapshotAsync ) );
    }
}

/// <summary>
/// Inputs for a single snapshot capture round. Identifies the version range
/// to apply (inclusive) and the topology the ephemeral cluster must match.
/// </summary>
/// <param name="Label">
/// Caller-supplied label ("snapshot-A" / "snapshot-B" / "verifier") used for
/// log messages and (per ADR-0019 A18) container retention naming on failure.
/// </param>
/// <param name="UpToVersion">Apply migrations with Version &lt;= this value.</param>
/// <param name="RequiredTopology">Container must match these axes (per A10).</param>
public sealed record SnapshotCaptureRequest(
    string Label,
    long UpToVersion,
    AerospikeTopologySignature RequiredTopology );

/// <summary>The structure of a cluster, as statements the resource runner can run.</summary>
public sealed record SnapshotCaptureResult( IReadOnlyList<string> Statements );
