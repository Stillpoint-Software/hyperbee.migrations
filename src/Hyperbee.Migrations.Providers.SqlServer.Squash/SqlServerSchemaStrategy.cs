using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// SQL Server squash strategy (ADR-0019). The body is the difference between the schema before
/// the range and the schema after it, scripted by DacFx.
/// </summary>
/// <remarks>The squash carries schema, not rows. Tables that got rows are reported.</remarks>
public sealed class SqlServerSchemaStrategy : ISquashStrategy
{
    private static readonly Regex Login = new( @"^(CREATE|ALTER|DROP) LOGIN (\[(?:[^\]]|\]\])+\])", RegexOptions.Compiled );

    private readonly SqlServerSnapshotCanonicalizer _canonicalizer;

    public string ProviderId => SqlServerTopologySignature.ProviderIdValue;

    public SqlServerSchemaStrategy( SqlServerSnapshotCanonicalizer canonicalizer )
    {
        _canonicalizer = canonicalizer ?? throw new ArgumentNullException( nameof( canonicalizer ) );
    }

    public async Task<SquashGenerationResult> GenerateAsync(
        ISquashGenerationContext context,
        IReadOnlyList<MigrationDescriptor> descriptors,
        SquashGenerationOptions options,
        CancellationToken cancellationToken = default )
    {
        if ( context is not SqlServerSquashGenerationContext sqlServer )
            return new SquashGenerationResult.Failed( $"{nameof( SqlServerSchemaStrategy )} needs a {nameof( SqlServerSquashGenerationContext )}." );

        var replaces = (descriptors ?? [])
            .Select( descriptor => descriptor.Attribute.Version )
            .Where( version => version >= (options?.LowerBound ?? long.MinValue) && version <= (options?.UpperBound ?? long.MaxValue) )
            .OrderBy( version => version )
            .ToArray();

        if ( replaces.Length == 0 )
            return new SquashGenerationResult.Failed( "There are no migrations in the version range." );

        var before = await sqlServer.CaptureSnapshotAsync( replaces[0] - 1, cancellationToken ).ConfigureAwait( false );
        var after = await sqlServer.CaptureSnapshotAsync( replaces[^1], cancellationToken ).ConfigureAwait( false );

        var script = _canonicalizer.Canonicalize( SqlServerSchemaSnapshot.Difference( before, after ) );

        // A login belongs to the server, and its password cannot be read back.
        if ( SqlServerSnapshotCanonicalizer.Batches( script ).Select( batch => Login.Match( batch ) ).FirstOrDefault( match => match.Success ) is { } login )
            return new SquashGenerationResult.Failed(
                $"The range creates or changes the login {login.Groups[2].Value}. A squash cannot carry logins. " +
                "Create it outside the migrations, or leave that migration out of the range." );

        if ( script.Contains( "$(DatabaseName)", StringComparison.Ordinal ) )
            return new SquashGenerationResult.Failed(
                "The range changes settings of the database itself, such as filegroups or full-text options. A squash cannot carry those." );

        script = before.LookUpGeneratedNames( script );

        return new SquashGenerationResult.Generated(
            Content: _canonicalizer.EmitScript( script ),
            Kind: ContentKind.SqlText,
            Encoding: ContentEncoding.Utf8,
            Replaces: replaces,
            Diagnostics: Diagnostics( script, before, after ).ToArray(),
            Topology: sqlServer.Topology );
    }

    private static IEnumerable<string> Diagnostics( string script, SqlServerSchemaSnapshot before, SqlServerSchemaSnapshot after )
    {
        if ( script.Length == 0 )
            yield return "[Empty] the range leaves the schema as it found it, so the squash has no statements.";

        foreach ( var (table, rows) in after.RowCounts )
        {
            var earlier = before.RowCounts.GetValueOrDefault( table );
            var added = rows - earlier;

            if ( added > 0 )
                yield return
                    $"[Data] {table}: the squashed migrations added {added} row(s) that the squash does not carry. " +
                    "If a new environment needs them, write them in a [DataMigration] after the squash.";

            if ( earlier > 0 && before.Columns[table].Except( after.Columns[table] ).ToArray() is { Length: > 0 } dropped )
                yield return
                    $"[Data] {table}: rows from before the range lose {string.Join( ", ", dropped )}. " +
                    "If the range moved those values to another column first, add that step to the script.";
        }
    }
}
