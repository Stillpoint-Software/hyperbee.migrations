using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Postgres.Squash;

/// <summary>
/// Postgres squash strategy that uses <c>pg_dump --schema-only</c> output as
/// the source of truth for the squash body (per ADR-0019, IR-CP-4 Red wins).
/// </summary>
/// <remarks>
/// <para>
/// An environment that already has the replaced migrations skips the squash body. A new database
/// runs it after the migrations that come before the range. So the body is the difference between
/// two snapshots: the ledger and the earlier migrations, and the same with the range applied.
/// </para>
/// <para>
/// The squash carries schema, not rows, and it can only add. A range that changes or drops
/// something from an earlier migration is refused.
/// </para>
/// </remarks>
public sealed class PgDumpSnapshotStrategy
{
    private readonly PostgresSnapshotCanonicalizer _canonicalizer;
    private readonly PostgresDataOpClassifier _dataOpClassifier;

    public PgDumpSnapshotStrategy(
        PostgresSnapshotCanonicalizer canonicalizer,
        PostgresDataOpClassifier dataOpClassifier )
    {
        _canonicalizer = canonicalizer ?? throw new ArgumentNullException( nameof( canonicalizer ) );
        _dataOpClassifier = dataOpClassifier ?? throw new ArgumentNullException( nameof( dataOpClassifier ) );
    }

    public async Task<SquashGenerationResult> GenerateAsync(
        PostgresSquashGenerationContext context,
        IReadOnlyList<MigrationDescriptor> descriptors,
        SquashGenerationOptions options,
        CancellationToken cancellationToken = default )
    {
        if ( context == null )
            return new SquashGenerationResult.Failed(
                "PgDumpSnapshotStrategy requires a PostgresSquashGenerationContext." );

        if ( descriptors == null || descriptors.Count == 0 )
            return new SquashGenerationResult.Failed( "No migrations supplied for squash." );

        try
        {
            // Topology: capture from the live ledger DB so the squash carries
            // the operator's actual server-major / extension set.
            await using var connection = await context.DataSource
                .OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
            var topology = await PostgresTopologySignature
                .CaptureAsync( connection, cancellationToken ).ConfigureAwait( false );

            // Bounds (per options or descriptor range).
            var lowerBound = options?.LowerBound ?? descriptors.Min( d => d.Attribute.Version );
            var upperBound = options?.UpperBound ?? descriptors.Max( d => d.Attribute.Version );

            // The set of versions this squash subsumes.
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
                content = PostgresSnapshotScript.Difference( before, after );
            }
            catch ( MigrationException ex )
            {
                return new SquashGenerationResult.Failed( ex.Message, ex );
            }

            // Per-statement classification + non-determinism scan. Diagnostics
            // populate the Generated.Diagnostics list so the CLI can surface
            // them.
            var diagnostics = new List<string>();
            var statements = PostgresSnapshotCanonicalizer.Statements( content );
            foreach ( var statementText in statements )
            {
                var ddl = PostgresStatementClassifier.Classify( statementText );
                var dataOp = _dataOpClassifier.Classify( statementText );

                if ( dataOp.EmissionHint != null )
                    diagnostics.Add(
                        $"[{ddl.Kind}] {ddl.SchemaName ?? "(none)"}.{ddl.ObjectName ?? "(none)"}: {dataOp.EmissionHint}" );

                if ( ddl.Kind == PostgresStatementKind.Unknown )
                    diagnostics.Add(
                        $"[Unknown] could not classify statement (length {statementText.Length}); " +
                        "review the squash output before applying. First 80 chars: " +
                        statementText.Substring( 0, Math.Min( 80, statementText.Length ) ).Replace( '\n', ' ' ) );
            }

            if ( content.Length == 0 )
            {
                diagnostics.Add( "[Empty] the range leaves the schema as it found it, so the squash body has no statements." );
                content = "-- The squashed migrations made no schema changes.\n";
            }

            // Final canonical-emission pass (for ADR-0022 script-form output).
            var emitted = _canonicalizer.EmitScript( content );

            return new SquashGenerationResult.Generated(
                Content: emitted,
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
                $"PgDumpSnapshotStrategy.GenerateAsync threw: {ex.Message}", ex );
        }
    }
}
