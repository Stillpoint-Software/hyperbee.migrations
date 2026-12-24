using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// SQLite squash strategy. The source of truth is <c>sqlite_schema</c>, where the engine
/// keeps the statement that creates each object (per ADR-0019).
/// </summary>
/// <remarks>
/// <para>
/// The body is the difference between two snapshots, as ADR-0019 describes: A, after the
/// migrations that come before the range, and B, after the range. A fresh install runs
/// those earlier migrations first and then the squash, so a body holding the whole schema
/// would try to create their tables a second time. When the range starts at the first
/// migration, A is empty and the body is the whole schema.
/// </para>
/// <para>
/// The squash carries schema, not rows. A table that the range left with more rows than it
/// started with is reported as a diagnostic.
/// </para>
/// </remarks>
public sealed class SchemaSnapshotStrategy : ISquashStrategy
{
    public string ProviderId => SqliteTopologySignature.ProviderIdValue;

    private readonly SqliteSnapshotCanonicalizer _canonicalizer;
    private readonly SqliteDataOpClassifier _dataOpClassifier;

    public SchemaSnapshotStrategy(
        SqliteSnapshotCanonicalizer canonicalizer,
        SqliteDataOpClassifier dataOpClassifier )
    {
        _canonicalizer = canonicalizer ?? throw new ArgumentNullException( nameof( canonicalizer ) );
        _dataOpClassifier = dataOpClassifier ?? throw new ArgumentNullException( nameof( dataOpClassifier ) );
    }

    public async Task<SquashGenerationResult> GenerateAsync(
        ISquashGenerationContext context,
        IReadOnlyList<MigrationDescriptor> descriptors,
        SquashGenerationOptions options,
        CancellationToken cancellationToken = default )
    {
        if ( context is not SqliteSquashGenerationContext sqliteContext )
            return new SquashGenerationResult.Failed(
                $"SchemaSnapshotStrategy requires SqliteSquashGenerationContext (received `{context?.GetType().Name ?? "<null>"}`)." );

        if ( descriptors == null || descriptors.Count == 0 )
            return new SquashGenerationResult.Failed( "No migrations supplied for squash." );

        try
        {
            var lowerBound = options?.LowerBound ?? descriptors.Min( d => d.Attribute.Version );
            var upperBound = options?.UpperBound ?? descriptors.Max( d => d.Attribute.Version );

            var replaces = descriptors
                .Select( d => d.Attribute.Version )
                .Where( v => v >= lowerBound && v <= upperBound )
                .OrderBy( v => v )
                .ToArray();

            if ( replaces.Length == 0 )
                return new SquashGenerationResult.Failed( $"No migrations in version range [{lowerBound}..{upperBound}]." );

            SqliteTopologySignature topology;
            await using ( var connection = await sqliteContext.ConnectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false ) )
                topology = await SqliteTopologySignature.CaptureAsync( connection, cancellationToken ).ConfigureAwait( false );

            var before = await sqliteContext.CaptureSnapshotAsync(
                new SnapshotCaptureRequest( "snapshot-A", replaces[0] - 1 ), cancellationToken ).ConfigureAwait( false );

            var after = await sqliteContext.CaptureSnapshotAsync(
                new SnapshotCaptureRequest( "snapshot-B", replaces[^1] ), cancellationToken ).ConfigureAwait( false );

            string canonicalized;
            try
            {
                canonicalized = _canonicalizer.Canonicalize( SqliteSnapshotScript.Difference( before, after ) );
            }
            catch ( MigrationException ex )
            {
                return new SquashGenerationResult.Failed( ex.Message, ex );
            }

            var diagnostics = new List<string>();
            diagnostics.AddRange( UncarriedRows( before, after ) );

            if ( canonicalized.Length == 0 )
            {
                diagnostics.Add( "[Empty] the range leaves the schema as it found it, so the squash body has no statements." );
                canonicalized = "-- The squashed migrations made no schema changes.\n";
            }
            else
            {
                diagnostics.AddRange( InspectStatements( canonicalized ) );
            }

            return new SquashGenerationResult.Generated(
                Content: _canonicalizer.EmitScript( canonicalized ),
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
            return new SquashGenerationResult.Failed( $"SchemaSnapshotStrategy.GenerateAsync threw: {ex.Message}", ex );
        }
    }

    private IEnumerable<string> InspectStatements( string script )
    {
        foreach ( var statement in SqliteStatementSplitter.Split( script ) )
        {
            var classified = SqliteStatementClassifier.Classify( statement );
            var dataOp = _dataOpClassifier.Classify( statement );

            if ( dataOp.EmissionHint != null )
                yield return $"[{classified.Kind}] {classified.ObjectName ?? "(none)"}: {dataOp.EmissionHint}";

            if ( classified.Kind == SqliteStatementKind.Unknown )
                yield return
                    $"[Unknown] could not classify statement (length {statement.Length}); " +
                    "review the squash output before applying. First 80 chars: " +
                    statement[..Math.Min( 80, statement.Length )].Replace( '\n', ' ' );
        }
    }

    private static IEnumerable<string> UncarriedRows( SqliteSchemaSnapshot before, SqliteSchemaSnapshot after )
    {
        foreach ( var (table, rows) in after.RowCounts.Select( c => (c.Key, c.Value) ) )
        {
            var startedWith = before.RowCounts.TryGetValue( table, out var count ) ? count : 0;

            if ( rows > startedWith )
                yield return
                    $"[Data] {table}: the squashed migrations added {rows - startedWith} row(s) that the squash does not carry. " +
                    "If a fresh install needs them, seed them in a [DataMigration] after the squash.";
        }
    }
}
