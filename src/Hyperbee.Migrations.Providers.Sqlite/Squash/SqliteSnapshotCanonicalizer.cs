using System.Text;
using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// SQLite-flavored <see cref="ISnapshotCanonicalizer"/>. Puts a schema script into one
/// byte form, so that the same schema always produces the same squash (per ADR-0019).
/// </summary>
/// <remarks>
/// SQLite stores each definition as its author typed it, so line endings, trailing
/// spaces and blank lines vary with the editor that wrote the migration. Those are
/// normalized. Quoted text is never touched: whitespace inside
/// <c>DEFAULT 'two  spaces'</c> is data.
/// </remarks>
public sealed class SqliteSnapshotCanonicalizer : ISnapshotCanonicalizer
{
    public string ProviderId => SqliteTopologySignature.ProviderIdValue;

    private static readonly Regex TrailingSpaces = new( @"[ \t]+(?=\n)", RegexOptions.Compiled );
    private static readonly Regex BlankLineRun = new( @"\n{3,}", RegexOptions.Compiled );

    public string Canonicalize( string snapshot )
    {
        ArgumentNullException.ThrowIfNull( snapshot );

        var statements = SqliteStatementSplitter.Split( snapshot )
            .Select( CanonicalizeStatement )
            .Select( SqliteStatementSplitter.Terminate );

        var result = string.Join( "\n\n", statements );
        return result.Length == 0 ? result : result + "\n";
    }

    /// <summary>
    /// The canonical form is already a script SQLite can run, so emission changes nothing.
    /// </summary>
    public string EmitScript( string canonicalContent ) => canonicalContent;

    internal static string CanonicalizeStatement( string statement )
    {
        var sb = new StringBuilder( statement.Length );

        foreach ( var span in SqliteLexer.Scan( statement ) )
        {
            var text = statement.Substring( span.Start, span.Length );

            sb.Append( span.Kind switch
            {
                SqliteLexer.SpanKind.Quoted => text,
                SqliteLexer.SpanKind.LineComment => text.TrimEnd(),
                SqliteLexer.SpanKind.BlockComment => NormalizeLineEndings( text ),
                _ => BlankLineRun.Replace( TrailingSpaces.Replace( NormalizeLineEndings( text ), "" ), "\n\n" )
            } );
        }

        return sb.ToString().Trim();
    }

    private static string NormalizeLineEndings( string text ) =>
        text.Replace( "\r\n", "\n" ).Replace( '\r', '\n' );
}
