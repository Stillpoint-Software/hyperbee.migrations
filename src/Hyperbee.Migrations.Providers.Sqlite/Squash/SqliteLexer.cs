namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// Cuts SQL text into code, quoted text and comments, so that callers can look for
/// keywords and terminators without mistaking the contents of a literal or a comment
/// for either.
/// </summary>
/// <remarks>
/// SQLite's rules differ from Postgres's in two ways that matter here: block comments do
/// not nest, and an identifier may be quoted four ways (<c>"x"</c>, <c>`x`</c>,
/// <c>[x]</c> and, for compatibility, <c>'x'</c>).
/// </remarks>
internal static class SqliteLexer
{
    internal enum SpanKind : byte
    {
        Code,
        Quoted,
        LineComment,
        BlockComment
    }

    internal readonly record struct Span( SpanKind Kind, int Start, int Length );

    internal static IEnumerable<Span> Scan( string sql )
    {
        var codeStart = 0;
        var i = 0;

        while ( i < sql.Length )
        {
            var kind = KindAt( sql, i );

            if ( kind == SpanKind.Code )
            {
                i++;
                continue;
            }

            if ( i > codeStart )
                yield return new Span( SpanKind.Code, codeStart, i - codeStart );

            var end = EndOf( sql, i, kind );
            yield return new Span( kind, i, end - i );

            i = end;
            codeStart = end;
        }

        if ( i > codeStart )
            yield return new Span( SpanKind.Code, codeStart, i - codeStart );
    }

    /// <summary>
    /// True when the text ends inside a <c>--</c> comment, where an appended <c>;</c>
    /// would become part of the comment instead of ending the statement.
    /// </summary>
    internal static bool EndsInLineComment( string sql )
    {
        var last = default( Span );
        foreach ( var span in Scan( sql ) )
            last = span;

        return last.Kind == SpanKind.LineComment;
    }

    /// <summary>Drops the whitespace and comments in front of the first token.</summary>
    internal static string TrimLeading( string sql )
    {
        foreach ( var span in Scan( sql ) )
        {
            if ( span.Kind == SpanKind.Quoted )
                return sql[span.Start..];

            if ( span.Kind != SpanKind.Code )
                continue;

            for ( var i = span.Start; i < span.Start + span.Length; i++ )
            {
                if ( !char.IsWhiteSpace( sql[i] ) )
                    return sql[i..];
            }
        }

        return "";
    }

    internal static bool IsWordChar( char c ) => char.IsLetterOrDigit( c ) || c == '_' || c == '$';

    private static SpanKind KindAt( string sql, int i )
    {
        var next = i + 1 < sql.Length ? sql[i + 1] : '\0';

        return sql[i] switch
        {
            '\'' or '"' or '`' or '[' => SpanKind.Quoted,
            '-' when next == '-' => SpanKind.LineComment,
            '/' when next == '*' => SpanKind.BlockComment,
            _ => SpanKind.Code
        };
    }

    private static int EndOf( string sql, int start, SpanKind kind )
    {
        switch ( kind )
        {
            case SpanKind.LineComment:
                {
                    // the newline stays outside the span: it is a token break, not comment text
                    var newline = sql.IndexOf( '\n', start );
                    return newline < 0 ? sql.Length : newline;
                }

            case SpanKind.BlockComment:
                {
                    var close = sql.IndexOf( "*/", start + 2, StringComparison.Ordinal );
                    return close < 0 ? sql.Length : close + 2;
                }
        }

        // [x] has no escape; the other three double the quote character to escape it
        if ( sql[start] == '[' )
        {
            var close = sql.IndexOf( ']', start );
            return close < 0 ? sql.Length : close + 1;
        }

        var quote = sql[start];
        var i = start + 1;

        while ( i < sql.Length )
        {
            if ( sql[i] != quote )
            {
                i++;
                continue;
            }

            if ( i + 1 < sql.Length && sql[i + 1] == quote )
            {
                i += 2;
                continue;
            }

            return i + 1;
        }

        return sql.Length;
    }
}
