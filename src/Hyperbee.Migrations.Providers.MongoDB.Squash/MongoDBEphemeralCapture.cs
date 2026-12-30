using Hyperbee.Migrations.Providers.MongoDB.Resources;
using Hyperbee.Migrations.Squash;
using MongoDB.Driver;

namespace Hyperbee.Migrations.Providers.MongoDB.Squash;

/// <summary>
/// MongoDB snapshot capture orchestrator. Consumes an
/// <see cref="IEphemeralProvisioner"/> for the container lifecycle; applies
/// migrations through a caller-supplied delegate; captures via
/// <see cref="MongoDBSnapshotCapture"/>.
/// </summary>
public sealed class MongoDBEphemeralCapture : IAsyncDisposable
{
    private readonly IEphemeralProvisioner _provisioner;
    private readonly Func<string, long, CancellationToken, Task> _applyMigrations;

    public MongoDBEphemeralCapture(
        Func<string, long, CancellationToken, Task> applyMigrations,
        IEphemeralProvisioner provisioner = null )
    {
        _applyMigrations = applyMigrations ?? throw new ArgumentNullException( nameof( applyMigrations ) );
        _provisioner = provisioner ?? new MongoDBEphemeralProvisioner();
    }

    /// <summary>Applies the migrations through a version and reads the structure.</summary>
    public Task<SnapshotCaptureResult> CaptureAsync(
        SnapshotCaptureRequest request,
        string image,
        CancellationToken cancellationToken ) =>
        BuildAsync( request.UpToVersion, script: null, image, cancellationToken );

    /// <summary>
    /// Applies the migrations before the squashed range, then the generated squash, which is what
    /// a new database does, and reads the structure.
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

        await using var fixture = await _provisioner.ProvisionAsync( hints, cancellationToken )
            .ConfigureAwait( false );

        await _applyMigrations( fixture.ConnectionString, upToVersion, cancellationToken )
            .ConfigureAwait( false );

        var client = new MongoClient( fixture.ConnectionString );

        if ( script != null )
            await MongoDBStatementExecutor.RunScriptAsync( client, script, cancellationToken ).ConfigureAwait( false );

        return new SnapshotCaptureResult( await MongoDBSnapshotCapture.CaptureAsync( client, cancellationToken ).ConfigureAwait( false ) );
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
