using System.Text;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// Splits a SQLite script into its statements.
/// </summary>
/// <remarks>
/// <para>
/// The universal <c>ScriptStatementSplitter</c> cannot be used here because a trigger
/// body contains statements of its own: <c>CREATE TRIGGER ... BEGIN ...; ...; END</c>.
/// This splitter follows the rule SQLite's own <c>sqlite3_complete()</c> uses: a
/// <c>CREATE TRIGGER</c> ends at a <c>;</c> that follows <c>; END</c>. That rule also
/// keeps the <c>END</c> of a <c>CASE</c> expression from ending the trigger, because
/// <c>CASE ... END</c> is never preceded by a <c>;</c>.
/// </para>
/// <para>
/// Comments inside a statement are kept, because SQLite stores them as part of the
/// object's definition. Comments between statements are dropped.
/// </para>
/// </remarks>
public static class SqliteStatementSplitter
{
    private enum TriggerState : byte
    {
        InBody,
        AfterSemicolon,
        AfterEnd
    }

    public static IReadOnlyList<string> Split( string script )
    {
        ArgumentNullException.ThrowIfNull( script );

        var results = new List<string>();
        var statement = new StringBuilder();
        var head = new List<string>( 3 );
        var trigger = TriggerState.InBody;

        foreach ( var span in SqliteLexer.Scan( script ) )
        {
            if ( span.Kind != SqliteLexer.SpanKind.Code )
            {
                var isComment = span.Kind != SqliteLexer.SpanKind.Quoted;

                if ( isComment && statement.Length == 0 )
                    continue;

                statement.Append( script, span.Start, span.Length );

                if ( !isComment )
                    trigger = TriggerState.InBody;

                continue;
            }

            var i = span.Start;
            var end = span.Start + span.Length;

            while ( i < end )
            {
                var c = script[i];

                if ( char.IsWhiteSpace( c ) )
                {
                    if ( statement.Length > 0 )
                        statement.Append( c );
                    i++;
                    continue;
                }

                if ( c == ';' )
                {
                    if ( IsTrigger( head ) && trigger != TriggerState.AfterEnd )
                    {
                        trigger = TriggerState.AfterSemicolon;
                        statement.Append( c );
                    }
                    else
                    {
                        Flush();
                    }

                    i++;
                    continue;
                }

                if ( !SqliteLexer.IsWordChar( c ) )
                {
                    trigger = TriggerState.InBody;
                    statement.Append( c );
                    i++;
                    continue;
                }

                var wordStart = i;
                while ( i < end && SqliteLexer.IsWordChar( script[i] ) )
                    i++;

                var word = script[wordStart..i];
                statement.Append( word );

                if ( head.Count < 3 )
                    head.Add( word );

                trigger = trigger == TriggerState.AfterSemicolon && IsWord( word, "END" )
                    ? TriggerState.AfterEnd
                    : TriggerState.InBody;
            }
        }

        Flush();
        return results;

        void Flush()
        {
            var text = statement.ToString().Trim();
            if ( text.Length > 0 )
                results.Add( text );

            statement.Clear();
            head.Clear();
            trigger = TriggerState.InBody;
        }
    }

    /// <summary>
    /// Ends a statement with <c>;</c>, on a line of its own when the statement ends in a
    /// <c>--</c> comment that would otherwise swallow it.
    /// </summary>
    public static string Terminate( string statement )
    {
        ArgumentNullException.ThrowIfNull( statement );
        return statement + (SqliteLexer.EndsInLineComment( statement ) ? "\n;" : ";");
    }

    // CREATE [TEMP | TEMPORARY] TRIGGER
    private static bool IsTrigger( List<string> head )
    {
        if ( head.Count < 2 || !IsWord( head[0], "CREATE" ) )
            return false;

        if ( IsWord( head[1], "TRIGGER" ) )
            return true;

        return head.Count > 2
            && (IsWord( head[1], "TEMP" ) || IsWord( head[1], "TEMPORARY" ))
            && IsWord( head[2], "TRIGGER" );
    }

    private static bool IsWord( string word, string expected ) =>
        string.Equals( word, expected, StringComparison.OrdinalIgnoreCase );
}
