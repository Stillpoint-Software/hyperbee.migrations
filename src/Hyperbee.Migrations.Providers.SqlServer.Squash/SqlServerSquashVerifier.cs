using System.Diagnostics;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// Builds one database from the original migrations and one from the squash, and requires DacFx
/// to find no difference between them (ADR-0019).
/// </summary>
public sealed class SqlServerSquashVerifier : ISquashVerifier
{
    private readonly SqlServerSnapshotCanonicalizer _canonicalizer;

    public string ProviderId => SqlServerTopologySignature.ProviderIdValue;

    public SqlServerSquashVerifier( SqlServerSnapshotCanonicalizer canonicalizer )
    {
        _canonicalizer = canonicalizer ?? throw new ArgumentNullException( nameof( canonicalizer ) );
    }

    public async Task<VerificationResult> VerifyAsync(
        ISquashGenerationContext context,
        SquashGenerationResult.Generated generated,
        CancellationToken cancellationToken = default )
    {
        if ( context is not SqlServerSquashGenerationContext sqlServer )
            return new VerificationResult.Failed( $"{nameof( SqlServerSquashVerifier )} needs a {nameof( SqlServerSquashGenerationContext )}.", "" );

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var squashed = await sqlServer.CaptureFromGeneratedAsync( generated, cancellationToken ).ConfigureAwait( false );
            var original = await sqlServer.CaptureSnapshotAsync( generated.Replaces[^1], cancellationToken ).ConfigureAwait( false );

            var difference = _canonicalizer.Canonicalize( SqlServerSchemaSnapshot.Difference( squashed, original ) );

            return difference.Length == 0
                ? new VerificationResult.Success( generated.Topology, stopwatch.Elapsed )
                : new VerificationResult.Failed(
                    "Squash verification failed: the schema built from the squash differs from the one built from the original migrations.",
                    $"-- what the squash misses --\n{difference}" );
        }
        catch ( Exception ex ) when ( ex is not OperationCanceledException )
        {
            return new VerificationResult.Failed( $"The generated squash does not run on an empty database: {ex.Message}", "", ex );
        }
    }
}
