using Aerospike.Client;
using Hyperbee.Migrations.Providers.Aerospike.Resources;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Aerospike.Squash;

/// <summary>
/// Aerospike snapshot capture orchestrator. Consumes an
/// <see cref="IEphemeralProvisioner"/> for the container lifecycle; applies
/// migrations through a caller-supplied delegate; reads the structure with <see cref="AerospikeSnapshotCapture"/>.
/// </summary>
public sealed class AerospikeEphemeralCapture : IAsyncDisposable
{
    private readonly IEphemeralProvisioner _provisioner;
    private readonly Func<string, int, long, CancellationToken, Task> _applyMigrations;

    public AerospikeEphemeralCapture(
        Func<string, int, long, CancellationToken, Task> applyMigrations,
        IEphemeralProvisioner provisioner = null )
    {
        _applyMigrations = applyMigrations ?? throw new ArgumentNullException( nameof( applyMigrations ) );
        _provisioner = provisioner ?? new AerospikeEphemeralProvisioner();
    }

    /// <summary>Applies the migrations through a version and reads the structure.</summary>
    public Task<SnapshotCaptureResult> CaptureAsync(
        SnapshotCaptureRequest request,
        string image,
        CancellationToken cancellationToken ) =>
        BuildAsync( request.UpToVersion, script: null, image, cancellationToken );

    /// <summary>
    /// Applies the migrations before the squashed range, then the generated squash, which is what
    /// a new cluster does, and reads the structure.
    /// </summary>
    public Task<SnapshotCaptureResult> CaptureFromGeneratedAsync(
        SquashGenerationResult.Generated generated,
        string image,
        CancellationToken cancellationToken ) =>
        BuildAsync( generated.Replaces[0] - 1, generated.Content, image, cancellationToken );

    private async Task<SnapshotCaptureResult> BuildAsync(
        long upToVersion,
        string script,
        string image,
        CancellationToken cancellationToken )
    {
        var hints = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase );
        if ( !string.IsNullOrWhiteSpace( image ) )
            hints["image"] = image;

        await using var rawFixture = await _provisioner.ProvisionAsync( hints, cancellationToken )
            .ConfigureAwait( false );

        if ( rawFixture is not AerospikeEphemeralFixture asFixture )
        {
            throw new InvalidOperationException(
                $"IEphemeralProvisioner returned `{rawFixture?.GetType().FullName}`; " +
                $"AerospikeEphemeralCapture requires `{nameof( AerospikeEphemeralFixture )}` " +
                "(or a derived type) so the snapshot pipeline can resolve the host/port." );
        }

        await _applyMigrations( asFixture.Host, asFixture.Port, upToVersion, cancellationToken )
            .ConfigureAwait( false );

        using var client = new AerospikeClient( asFixture.Host, asFixture.Port );

        if ( script != null )
            await AerospikeStatementExecutor.RunScriptAsync( client, script, cancellationToken ).ConfigureAwait( false );

        return new SnapshotCaptureResult( await AerospikeSnapshotCapture.CaptureAsync( client, cancellationToken ).ConfigureAwait( false ) );
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
