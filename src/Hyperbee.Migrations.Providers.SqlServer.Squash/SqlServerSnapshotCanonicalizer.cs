using System.Text;
using System.Text.RegularExpressions;
using Hyperbee.Migrations.Providers.SqlServer.Resources;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// Reduces a DacFx deployment script to the batches that change the schema, in one byte form
/// (ADR-0019). What goes away is for sqlcmd: its variables, its messages and its checks.
/// </summary>
public sealed class SqlServerSnapshotCanonicalizer : ISnapshotCanonicalizer
{
    private static readonly Regex Scaffolding = new(
        @"^(" +
        @"((:setvar|:on)\s[^\n]*\n?)+" +
        @"|USE \[\$\(DatabaseName\)\];" +
        @"|PRINT N'(?:[^']|'')*';" +
        @"|SET ANSI_NULLS, ANSI_PADDING, ANSI_WARNINGS, ARITHABORT, CONCAT_NULL_YIELDS_NULL, QUOTED_IDENTIFIER ON;\s*SET NUMERIC_ROUNDABORT OFF;" +
        @"|IF N'\$\(__IsSqlCmdEnabled\)' NOT LIKE N'True'.*" +
        @")$",
        RegexOptions.Compiled | RegexOptions.Singleline );

    private static readonly Regex LeadingComment = new( @"^\s*/\*.*?\*/\s*", RegexOptions.Compiled | RegexOptions.Singleline );

    public string ProviderId => SqlServerTopologySignature.ProviderIdValue;

    public string Canonicalize( string snapshot )
    {
        ArgumentNullException.ThrowIfNull( snapshot );

        return Join( Batches( snapshot )
            .Where( batch => !Scaffolding.IsMatch( LeadingComment.Replace( batch, "" ).Trim() ) )
            .Where( batch => LeadingComment.Replace( batch, "" ).Length > 0 ) );
    }

    public string EmitScript( string canonicalContent ) =>
        canonicalContent.Length > 0 ? canonicalContent : "-- The squashed migrations made no schema changes.\n";

    internal static IEnumerable<string> Batches( string script ) =>
        SqlServerBatchSplitter.Split( script ).Select( batch => NormalizeLineEndings( batch.Text ).Trim() );

    internal static string Join( IEnumerable<string> batches )
    {
        var script = string.Join( "\nGO\n\n", batches );
        return script.Length == 0 ? script : script + "\n";
    }

    // DacFx uses the line ending of the machine it runs on. Inside quotes it is data.
    private static string NormalizeLineEndings( string text )
    {
        var result = new StringBuilder( text.Length );
        var closing = '\0';
        var comments = 0;

        for ( var i = 0; i < text.Length; i++ )
        {
            var c = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';

            if ( closing != '\0' )
            {
                if ( c == closing )
                    closing = '\0';
            }
            else if ( c == '\r' && next == '\n' )
            {
                continue;
            }
            else if ( (c == '/' && next == '*') || (comments > 0 && c == '*' && next == '/') )
            {
                comments += c == '/' ? 1 : -1;
                result.Append( c );
                i++;
                c = next;
            }
            else if ( comments == 0 && c == '-' && next == '-' )
            {
                var end = text.IndexOf( '\n', i );
                var comment = end < 0 ? text[i..] : text[i..end];
                result.Append( comment.TrimEnd( '\r' ) );
                i += comment.Length - 1;
                continue;
            }
            else if ( comments == 0 && c is '\'' or '"' or '[' )
            {
                closing = c == '[' ? ']' : c;
            }

            result.Append( c );
        }

        return result.ToString();
    }
}
