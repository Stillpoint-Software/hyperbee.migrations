using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hyperbee.Migrations.Providers.Aerospike.Squash;

/// <summary>
/// Generates an Aerospike squash from the <c>sindex</c> and <c>udf-list</c> info commands (per ADR-0019).
/// </summary>
/// <remarks>
/// <para>
/// An environment that already has the replaced migrations skips the squash body. A new database
/// runs it after the migrations that come before the range. So the body is the difference between
/// two snapshots: the ledger and the earlier migrations, and the same with the range applied.
/// </para>
/// <para>
/// The squash carries secondary indexes, not records, and it can only add. A range that changes or drops
/// something from an earlier migration is refused, and so is one that adds something the statement
/// grammar has no form for, such as a UDF module or an index on the parts of a list.
/// </para>
/// </remarks>
public sealed class InfoSnapshotStrategy
{
    private readonly ILogger<InfoSnapshotStrategy> _logger;

    public InfoSnapshotStrategy( ILogger<InfoSnapshotStrategy> logger = null )
    {
        _logger = logger ?? NullLogger<InfoSnapshotStrategy>.Instance;
    }

    /// <summary>
    /// Optional path to a directory containing the user's migration source
    /// files. When set, the strategy walks the directory via
    /// <see cref="AerospikeMigrationSourceScanner"/> and refuses generation
    /// if any <see cref="Migration"/>-derived class in the squash range
    /// matches the data-op heuristic without an explicit
    /// <c>[DataMigration]</c> or <c>[StructuralOnly]</c> annotation
    /// (per ADR-0019 A5). When null, the source-scan refusal gate is skipped.
    /// </summary>
    public string MigrationSourceRoot { get; init; }

    public async Task<SquashGenerationResult> GenerateAsync(
        AerospikeSquashGenerationContext context,
        IReadOnlyList<MigrationDescriptor> descriptors,
        SquashGenerationOptions options,
        CancellationToken cancellationToken = default )
    {
        if ( context == null )
            return new SquashGenerationResult.Failed(
                "InfoSnapshotStrategy requires a AerospikeSquashGenerationContext." );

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
                var verdicts = AerospikeMigrationSourceScanner.Scan( MigrationSourceRoot );
                var unannotated = verdicts.Where( v => v.RequiresAnnotation ).ToArray();
                if ( unannotated.Length > 0 )
                {
                    var names = string.Join( ", ", unannotated.Select( v => v.ClassName ) );
                    _logger.LogWarning(
                        "Aerospike squash refused: {Count} migration class(es) match the data-op heuristic without [DataMigration]/[StructuralOnly] annotation: {Classes}",
                        unannotated.Length, names );
                    return new SquashGenerationResult.Failed(
                        $"Aerospike squash refused: {unannotated.Length} migration class(es) match the data-op heuristic without an explicit [DataMigration] or [StructuralOnly] annotation (ADR-0019 A5). " +
                        $"Classes: {names}. " +
                        "Annotate each migration explicitly or move it outside the squash range." );
                }
            }

            // Topology: capture from the live cluster so the squash carries
            // the operator's actual version + edition + namespace
            // settings.
            var topology = await AerospikeTopologySignature
                .CaptureAsync( context.Client, context.Namespace, cancellationToken )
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
                var added = SquashSnapshot.Added( before.Statements, after.Statements );
                var unsupported = added.Where( x => x.StartsWith( AerospikeSnapshotCapture.Unsupported, StringComparison.Ordinal ) ).ToArray();
                if ( unsupported.Length > 0 )
                    return new SquashGenerationResult.Failed(
                        "The range adds something that the squash has no statement for. Create it in a migration outside the range: " +
                        string.Join( " | ", unsupported.Select( x => x[AerospikeSnapshotCapture.Unsupported.Length..] ) ) );

                content = SquashSnapshot.ToScript( added );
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
                "Aerospike squash generated: range [{Lower}..{Upper}], {ReplaceCount} migration(s) replaced, {Length} bytes",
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
                $"InfoSnapshotStrategy.GenerateAsync threw: {ex.Message}", ex );
        }
    }
}
