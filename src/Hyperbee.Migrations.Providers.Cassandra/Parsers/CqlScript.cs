using System.Text;
using System.Text.RegularExpressions;

namespace Hyperbee.Migrations.Providers.Cassandra.Parsers;

/// <summary>Splits a CQL script, because the database takes one statement at a time.</summary>
internal static class CqlScript
{
    // A comment, or text in which a semicolon does not end the statement. One that is not
    // closed runs to the end, and the database reports it.
    private static readonly Regex Token = new(
        @"(?<comment>--[^\n]*|//[^\n]*|/\*.*?(\*/|$))|'[^']*('|$)|""[^""]*(""|$)|\$\$.*?(\$\$|$)|(?<end>;)|.",
        RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.ExplicitCapture );

    private static readonly Regex OpenBatch = new( @"^BEGIN\s(?!.*\sAPPLY\s+BATCH$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Singleline );
    private static readonly Regex Use = new( @"^USE\s", RegexOptions.Compiled | RegexOptions.IgnoreCase );

    public static IReadOnlyList<string> Split( string script )
    {
        var statements = new List<string>();
        var current = new StringBuilder();

        foreach ( Match token in Token.Matches( script.TrimStart( '\uFEFF' ) ) )
        {
            if ( token.Groups["comment"].Success )
                current.Append( ' ' );
            else if ( !token.Groups["end"].Success )
                current.Append( token.Value );
            else if ( OpenBatch.IsMatch( current.ToString().Trim() ) )
                current.Append( ';' ); // ends a statement inside the batch
            else
                Finish();
        }

        Finish();
        return statements;

        void Finish()
        {
            var statement = current.ToString().Trim();
            current.Clear();

            if ( statement.Length == 0 )
                return;

            // It would change the keyspace of the application's session, not only of this script.
            if ( Use.IsMatch( statement ) )
                throw new MigrationException( $"`{statement}` is not supported in a script. Write the keyspace in front of each name, as in `my_keyspace.users`." );

            statements.Add( statement );
        }
    }
}
