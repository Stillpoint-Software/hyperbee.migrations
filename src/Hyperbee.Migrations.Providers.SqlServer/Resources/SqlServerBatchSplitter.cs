using System.Globalization;

namespace Hyperbee.Migrations.Providers.SqlServer.Resources;

// Splits a script into the batches that `GO` separates. `GO` is not T-SQL: sqlcmd and SSMS
// act on it and never send it, and some statements (CREATE SCHEMA, CREATE VIEW, CREATE
// PROCEDURE) must be the first in their batch. As in those tools, a separator is a line that
// holds only `GO`, an optional repeat count and an optional `--` comment, and `GO` inside a
// string, a quoted identifier or a block comment is text.
//
// This does not split statements. The server parses each batch.
internal static class SqlServerBatchSplitter
{
    // Line is the 1-based line of the script on which the batch starts, so that a line
    // number in a server error can be mapped back to the file.
    internal readonly record struct Batch( string Text, int Line, int Count );

    public static IReadOnlyList<Batch> Split( string script )
    {
        ArgumentNullException.ThrowIfNull( script );

        var batches = new List<Batch>();

        var batchStart = 0;
        var batchLine = 1;
        var line = 1;
        var position = 0;

        var closing = '\0';     // the character that ends the open string or identifier
        var commentDepth = 0;   // T-SQL block comments nest

        while ( position < script.Length )
        {
            var lineEnd = script.IndexOf( '\n', position );
            var next = lineEnd < 0 ? script.Length : lineEnd + 1;
            var text = script.AsSpan( position, next - position );

            if ( closing == '\0' && commentDepth == 0 && TryReadSeparator( text, line, out var count ) )
            {
                Add( position, count );
                batchStart = next;
                batchLine = line + 1;
            }
            else
            {
                Scan( text, ref closing, ref commentDepth );
            }

            position = next;
            line++;
        }

        Add( script.Length, 1 );

        return batches;

        void Add( int end, int count )
        {
            var text = script[batchStart..end];

            if ( count > 0 && !string.IsNullOrWhiteSpace( text ) )
                batches.Add( new Batch( text, batchLine, count ) );
        }
    }

    private static bool TryReadSeparator( ReadOnlySpan<char> text, int line, out int count )
    {
        count = 1;
        text = text.Trim();

        if ( !text.StartsWith( "GO", StringComparison.OrdinalIgnoreCase ) )
            return false;

        var rest = text[2..];

        if ( rest.Length > 0 && !char.IsWhiteSpace( rest[0] ) && rest[0] != ';' && !rest.StartsWith( "--" ) )
            return false; // GOTO, or an identifier that starts with GO

        var comment = rest.IndexOf( "--" );
        if ( comment >= 0 )
            rest = rest[..comment];

        // sqlcmd rejects `GO;`. Sent to the server it can pass as a column alias, so accept
        // it as the separator it was meant to be.
        rest = rest.Trim().TrimEnd( ';' ).Trim();

        if ( rest.IsEmpty )
            return true;

        if ( int.TryParse( rest, NumberStyles.None, CultureInfo.InvariantCulture, out count ) )
            return true;

        throw new MigrationException(
            $"Line {line}: `{text.ToString()}` is not a valid batch separator. Use `GO` or `GO <count>` on its own line." );
    }

    private static void Scan( ReadOnlySpan<char> text, ref char closing, ref int commentDepth )
    {
        for ( var i = 0; i < text.Length; i++ )
        {
            var c = text[i];
            var following = i + 1 < text.Length ? text[i + 1] : '\0';

            if ( commentDepth > 0 )
            {
                if ( c == '*' && following == '/' )
                {
                    commentDepth--;
                    i++;
                }
                else if ( c == '/' && following == '*' )
                {
                    commentDepth++;
                    i++;
                }
            }
            else if ( closing != '\0' )
            {
                if ( c == closing && following == closing )
                    i++; // a doubled closing character is an escape
                else if ( c == closing )
                    closing = '\0';
            }
            else if ( c == '-' && following == '-' )
            {
                return;
            }
            else if ( c == '/' && following == '*' )
            {
                commentDepth++;
                i++;
            }
            else if ( c is '\'' or '"' )
            {
                closing = c;
            }
            else if ( c == '[' )
            {
                closing = ']';
            }
        }
    }
}
