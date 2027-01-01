using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Postgres.Squash;

/// <summary>
/// Postgres snapshot canonicalizer. Normalizes
/// <c>pg_dump --schema-only</c> output into a deterministic byte form for
/// the C12 generation determinism gate (per ADR-0019).
/// </summary>
/// <remarks>
/// Works on whole statements, not on lines, because a line inside a function body can look like
/// something that pg_dump added:
/// <list type="number">
///   <item>Drop comments, and the <c>\restrict</c> / <c>\unrestrict</c> directives of pg_dump 16+.</item>
///   <item>Drop the session settings (<c>SET</c>, <c>RESET</c>, <c>set_config</c>), which depend
///         on the server version.</item>
///   <item>Normalize line endings to LF, and put one blank line between statements.</item>
///   <item>Refuse <c>CREATE INDEX CONCURRENTLY</c> (ADR-0019 A2), and a function with a
///         <c>BEGIN ATOMIC</c> body, which the splitter would cut into pieces.</item>
/// </list>
/// </remarks>
public sealed class PostgresSnapshotCanonicalizer
{
    private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    private static readonly Regex SessionSetting = new(
        @"^(?:(?:SET|RESET)\s|SELECT\s+pg_catalog\.set_config\s*\()", Opts );

    private static readonly Regex CreateIndexConcurrently = new(
        @"^CREATE\s+(?:UNIQUE\s+)?INDEX\s+CONCURRENTLY\b", Opts );

    private static readonly Regex AtomicBody = new(
        @"^CREATE\s+(?:OR\s+REPLACE\s+)?(?:FUNCTION|PROCEDURE)\b[^$]*\bBEGIN\s+ATOMIC\b", Opts );

    public string Canonicalize( string snapshot )
    {
        ArgumentNullException.ThrowIfNull( snapshot );
        return SquashSnapshot.ToScript( Statements( snapshot ) );
    }

    /// <summary>The statements of a dump that define the schema, in the order pg_dump wrote them.</summary>
    internal static IReadOnlyList<string> Statements( string snapshot )
    {
        var statements = PostgresStatementSplitter
            .Split( snapshot.Replace( "\r\n", "\n" ).Replace( '\r', '\n' ) )
            .Where( statement => !SessionSetting.IsMatch( statement ) )
            .ToArray();

        foreach ( var statement in statements )
        {
            if ( CreateIndexConcurrently.IsMatch( statement ) )
                throw new MigrationException(
                    "Snapshot contains `CREATE INDEX CONCURRENTLY` — refused per ADR-0019 amendment A2. " +
                    "pg_dump --schema-only does not emit it; check for operator-authored migrations leaking " +
                    "into the squash range. Drop CONCURRENTLY or exclude the offending migration before squash." );

            if ( AtomicBody.IsMatch( statement ) )
                throw new MigrationException(
                    "The squash cannot carry a function or procedure with a `BEGIN ATOMIC` body. " +
                    "Write the body as a quoted string (`AS $$ ... $$`), or leave its migration out of the range. " +
                    $"It starts with: {statement[..Math.Min( 80, statement.Length )].Replace( '\n', ' ' )}" );
        }

        return statements;
    }

    /// <summary>The canonical form is already a script, so this returns it unchanged.</summary>
    public string EmitScript( string canonicalContent ) => canonicalContent;
}
