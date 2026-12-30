using Hyperbee.Migrations.Providers.OpenSearch.Resources;
using Hyperbee.Migrations.Squash;
using OpenSearch.Client;

namespace Hyperbee.Migrations.Providers.OpenSearch.Squash;

/// <summary>
/// OpenSearch snapshot capture orchestrator. Consumes an
/// <see cref="IEphemeralProvisioner"/> for the container lifecycle; applies
/// migrations through a caller-supplied delegate; captures via
/// <see cref="OpenSearchSnapshotCapture"/>.
/// </summary>
public sealed class OpenSearchEphemeralCapture : IAsyncDisposable
{
    private readonly IEphemeralProvisioner _provisioner;
    private readonly Func<Uri, long, CancellationToken, Task> _applyMigrations;

    public OpenSearchEphemeralCapture(
        Func<Uri, long, CancellationToken, Task> applyMigrations,
        IEphemeralProvisioner provisioner = null )
    {
        _applyMigrations = applyMigrations ?? throw new ArgumentNullException( nameof( applyMigrations ) );
        _provisioner = provisioner ?? new OpenSearchEphemeralProvisioner();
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

        if ( rawFixture is not OpenSearchEphemeralFixture osFixture )
        {
            throw new InvalidOperationException(
                $"IEphemeralProvisioner returned `{rawFixture?.GetType().FullName}`; " +
                $"OpenSearchEphemeralCapture requires `{nameof( OpenSearchEphemeralFixture )}` " +
                "(or a derived type) so the snapshot pipeline can resolve the endpoint URI." );
        }

        await _applyMigrations( osFixture.Endpoint, upToVersion, cancellationToken )
            .ConfigureAwait( false );

        var client = new OpenSearchClient( new ConnectionSettings( osFixture.Endpoint )
            .DefaultIndex( OpenSearchMigrationOptions.DefaultLedgerIndex ) );

        if ( script != null )
            await OpenSearchStatementExecutor.RunScriptAsync( client, script, cancellationToken ).ConfigureAwait( false );

        return new SnapshotCaptureResult(
            await OpenSearchSnapshotCapture.CaptureAsync( client, "_plugins/_ism", cancellationToken ).ConfigureAwait( false ) );
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
