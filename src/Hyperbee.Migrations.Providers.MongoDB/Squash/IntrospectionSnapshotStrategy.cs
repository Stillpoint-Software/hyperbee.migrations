using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hyperbee.Migrations.Providers.MongoDB.Squash;

/// <summary>
/// Generates a MongoDB squash from <c>listCollections</c> and <c>listIndexes</c> (per ADR-0019).
/// </summary>
/// <remarks>
/// <para>
/// An environment that already has the replaced migrations skips the squash body. A new database
/// runs it after the migrations that come before the range. So the body is the difference between
/// two snapshots: the ledger and the earlier migrations, and the same with the range applied.
/// </para>
/// <para>
/// The squash carries structure, not documents, and it can only add. A range that changes or drops
/// something from an earlier migration is refused.
/// </para>
/// <para>
/// <b>MigrationSourceRoot gate</b>: per Aerospike Phase 1 Sev 1 D / OpenSearch
/// Task 2.7, the strategy exposes a <see cref="MigrationSourceRoot"/> init-
/// property that (when set) drives a Roslyn-based migration source scan
/// refusing squash generation if any <c>[Migration]</c>-attributed class
/// contains data ops without an explicit annotation. The MongoDB scanner
/// ships in a follow-up task; until then, the property defaults to null
/// and the gate is skipped.
/// </para>
/// </remarks>
public sealed class IntrospectionSnapshotStrategy
{
    private readonly ILogger<IntrospectionSnapshotStrategy> _logger;

    public IntrospectionSnapshotStrategy( ILogger<IntrospectionSnapshotStrategy> logger = null )
    {
        _logger = logger ?? NullLogger<IntrospectionSnapshotStrategy>.Instance;
    }

    /// <summary>
    /// Optional path to a directory containing the user's migration source
    /// files. When set, the strategy walks the directory via
    /// <see cref="MongoDBMigrationSourceScanner"/> and refuses generation
    /// if any <see cref="Migration"/>-derived class in the squash range
    /// matches the data-op heuristic without an explicit
    /// <c>[DataMigration]</c> or <c>[StructuralOnly]</c> annotation
    /// (per ADR-0019 A5). When null, the source-scan refusal gate is skipped.
    /// </summary>
    public string MigrationSourceRoot { get; init; }

    public async Task<SquashGenerationResult> GenerateAsync(
        MongoDBSquashGenerationContext context,
        IReadOnlyList<MigrationDescriptor> descriptors,
        SquashGenerationOptions options,
        CancellationToken cancellationToken = default )
    {
        if ( context == null )
            return new SquashGenerationResult.Failed(
                "IntrospectionSnapshotStrategy requires a MongoDBSquashGenerationContext." );

        if ( descriptors == null || descriptors.Count == 0 )
            return new SquashGenerationResult.Failed( "No migrations supplied for squash." );

        try
        {
            // Source-scan refusal gate (ADR-0019 A5). When MigrationSourceRoot
            // is set, walk the migration assemblies' source tree and refuse
            // generation if any class extending Migration looks like a data op
            // without an explicit annotation. Runs BEFORE topology capture so
            // a refused squash does not waste a cluster probe.
            if ( !string.IsNullOrWhiteSpace( MigrationSourceRoot ) )
            {
                var verdicts = MongoDBMigrationSourceScanner.Scan( MigrationSourceRoot );
                var unannotated = verdicts.Where( v => v.RequiresAnnotation ).ToArray();
                if ( unannotated.Length > 0 )
                {
                    var names = string.Join( ", ", unannotated.Select( v => v.ClassName ) );
                    _logger.LogWarning(
                        "MongoDB squash refused: {Count} migration class(es) match the data-op heuristic without [DataMigration]/[StructuralOnly] annotation: {Classes}",
                        unannotated.Length, names );
                    return new SquashGenerationResult.Failed(
                        $"MongoDB squash refused: {unannotated.Length} migration class(es) match the data-op heuristic without an explicit [DataMigration] or [StructuralOnly] annotation (ADR-0019 A5). " +
                        $"Classes: {names}. " +
                        "Annotate each migration explicitly or move it outside the squash range." );
                }
            }

            // Topology: capture from the live cluster so the squash carries
            // the operator's actual version + FCV + deployment + concerns.
            var topology = await MongoDBTopologySignature
                .CaptureAsync( context.Client, context.DatabaseName, cancellationToken )
                .ConfigureAwait( false );

            // Bounds (per options or descriptor range).
            var lowerBound = options?.LowerBound ?? descriptors.Min( d => d.Attribute.Version );
            var upperBound = options?.UpperBound ?? descriptors.Max( d => d.Attribute.Version );

            var replaces = descriptors
                .Where( d => d.Attribute.Version >= lowerBound && d.Attribute.Version <= upperBound )
                .Select( d => d.Attribute.Version )
                .OrderBy( v => v )
                .ToArray();

            if ( replaces.Length == 0 )
                return new SquashGenerationResult.Failed(
                    $"No migrations in version range [{lowerBound}..{upperBound}]." );

            var before = await context.CaptureSnapshotAsync(
                new SnapshotCaptureRequest( "snapshot-A", replaces[0] - 1, topology ),
                cancellationToken ).ConfigureAwait( false );

            var after = await context.CaptureSnapshotAsync(
                new SnapshotCaptureRequest( "snapshot-B", replaces[^1], topology ),
                cancellationToken ).ConfigureAwait( false );

            string content;
            try
            {
                content = SquashSnapshot.ToScript( SquashSnapshot.Added( before.Statements, after.Statements ) );
            }
            catch ( MigrationException ex )
            {
                return new SquashGenerationResult.Failed( ex.Message, ex );
            }

            var diagnostics = new List<string>();
            if ( content.Length == 0 )
            {
                diagnostics.Add( "[Empty] the range leaves the structure as it found it, so the squash body has no statements." );
                content = "-- The squashed migrations made no structural changes.\n";
            }

            _logger.LogInformation(
                "MongoDB squash generated: range [{Lower}..{Upper}], {ReplaceCount} migration(s) replaced, {Length} bytes",
                lowerBound, upperBound, replaces.Length, content.Length );

            return new SquashGenerationResult.Generated(
                Content: content,
                Kind: ContentKind.SqlText,
                Encoding: ContentEncoding.Utf8,
                Replaces: replaces,
                Diagnostics: diagnostics,
                Topology: topology );
        }
        catch ( OperationCanceledException )
        {
            throw;
        }
        catch ( Exception ex )
        {
            return new SquashGenerationResult.Failed(
                $"IntrospectionSnapshotStrategy.GenerateAsync threw: {ex.Message}", ex );
        }
    }
}
