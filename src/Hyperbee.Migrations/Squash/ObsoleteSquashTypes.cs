using System.ComponentModel;

namespace Hyperbee.Migrations.Squash;

// Provider packages before 4.2 (5.1 for Postgres) load these types at startup. Nothing in this
// repository uses them. They stay until the next major version (ADR-0033).

internal static class ObsoleteSquashTypes
{
    public const string Message = "Not used. A provider implements ISquashProvider. This type remains only so that provider packages before 4.2 still work.";
}

[Obsolete( ObsoleteSquashTypes.Message )]
[EditorBrowsable( EditorBrowsableState.Never )]
public interface IDataOpClassifier
{
    DataOpClassification Classify( string statementOrCallSite );
}

[Obsolete( ObsoleteSquashTypes.Message )]
[EditorBrowsable( EditorBrowsableState.Never )]
public interface ISnapshotCanonicalizer
{
    string ProviderId { get; }
    string Canonicalize( string snapshot );
    string EmitScript( string canonicalContent );
}

[Obsolete( ObsoleteSquashTypes.Message )]
[EditorBrowsable( EditorBrowsableState.Never )]
public interface ISquashGenerationContext
{
    string ProviderId { get; }
    string SquashName { get; }
    long SquashVersion { get; }
}

[Obsolete( ObsoleteSquashTypes.Message )]
[EditorBrowsable( EditorBrowsableState.Never )]
public interface ISquashStrategy
{
    string ProviderId { get; }
    Task<SquashGenerationResult> GenerateAsync(
        ISquashGenerationContext context,
        IReadOnlyList<MigrationDescriptor> descriptors,
        SquashGenerationOptions options,
        CancellationToken cancellationToken = default );
}

[Obsolete( ObsoleteSquashTypes.Message )]
[EditorBrowsable( EditorBrowsableState.Never )]
public interface ISquashVerifier
{
    string ProviderId { get; }
    Task<VerificationResult> VerifyAsync(
        ISquashGenerationContext context,
        SquashGenerationResult.Generated generated,
        CancellationToken cancellationToken = default );
}

[Obsolete( ObsoleteSquashTypes.Message )]
[EditorBrowsable( EditorBrowsableState.Never )]
public sealed class NullSquashStrategy : ISquashStrategy
{
    public string ProviderId { get; }
    public string RoadmapPhase { get; }
    public NullSquashStrategy( string providerId, string roadmapPhase )
    {
        if ( string.IsNullOrWhiteSpace( providerId ) )
            throw new ArgumentException( "providerId is required.", nameof( providerId ) );
        if ( string.IsNullOrWhiteSpace( roadmapPhase ) )
            throw new ArgumentException( "roadmapPhase is required.", nameof( roadmapPhase ) );

        ProviderId = providerId;
        RoadmapPhase = roadmapPhase;
    }

    public Task<SquashGenerationResult> GenerateAsync(
        ISquashGenerationContext context,
        IReadOnlyList<MigrationDescriptor> descriptors,
        SquashGenerationOptions options,
        CancellationToken cancellationToken = default )
    {
        var detail =
            $"Squash codegen for `{ProviderId}` ships in {RoadmapPhase}; see release roadmap. " +
            "Current options: continue applying migrations individually.";

        return Task.FromResult<SquashGenerationResult>(
            new SquashGenerationResult.Failed( detail ) );
    }
}

[Obsolete( ObsoleteSquashTypes.Message )]
[EditorBrowsable( EditorBrowsableState.Never )]
public sealed record SquashStrategyDescriptor(
    ITopologySignature TopologySignature,
    IDataOpClassifier DataOpClassifier,
    ISquashStrategy Generator,
    ISquashVerifier Verifier,
    ISnapshotCanonicalizer Canonicalizer )
{
    public void EnsureValid()
    {
        if ( TopologySignature == null )
            throw new MigrationException( "SquashStrategyDescriptor.TopologySignature is null." );
        if ( DataOpClassifier == null )
            throw new MigrationException( "SquashStrategyDescriptor.DataOpClassifier is null." );
        if ( Generator == null )
            throw new MigrationException( "SquashStrategyDescriptor.Generator is null." );
        if ( Verifier == null )
            throw new MigrationException( "SquashStrategyDescriptor.Verifier is null." );
        if ( Canonicalizer == null )
            throw new MigrationException( "SquashStrategyDescriptor.Canonicalizer is null." );

        var providerId = TopologySignature.ProviderId;
        if ( !string.Equals( Generator.ProviderId, providerId, StringComparison.Ordinal ) )
            throw new MigrationException(
                $"SquashStrategyDescriptor.Generator provider id '{Generator.ProviderId}' " +
                $"does not match TopologySignature.ProviderId '{providerId}'." );
        if ( !string.Equals( Verifier.ProviderId, providerId, StringComparison.Ordinal ) )
            throw new MigrationException(
                $"SquashStrategyDescriptor.Verifier provider id '{Verifier.ProviderId}' " +
                $"does not match TopologySignature.ProviderId '{providerId}'." );
        if ( !string.Equals( Canonicalizer.ProviderId, providerId, StringComparison.Ordinal ) )
            throw new MigrationException(
                $"SquashStrategyDescriptor.Canonicalizer provider id '{Canonicalizer.ProviderId}' " +
                $"does not match TopologySignature.ProviderId '{providerId}'." );
    }
}
