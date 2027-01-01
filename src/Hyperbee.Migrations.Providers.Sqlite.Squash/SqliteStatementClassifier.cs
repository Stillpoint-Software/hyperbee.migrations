using System.Text.RegularExpressions;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// A statement with its kind and the object it names. <paramref name="SchemaName"/> is
/// the attached-database alias when the statement gives one (<c>main.users</c>).
/// </summary>
public sealed record ClassifiedStatement(
    SqliteStatementKind Kind,
    string SchemaName,
    string ObjectName,
    string Body );

/// <summary>
/// Classifies a SQLite statement (already split by <see cref="SqliteStatementSplitter"/>)
/// into a typed <see cref="ClassifiedStatement"/>.
/// </summary>
public static class SqliteStatementClassifier
{
    private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    // any of SQLite's four quoting forms, or a bare word
    private const string Identifier =
        @"(?:""(?:[^""]|"""")+""|`(?:[^`]|``)+`|\[[^\]]+\]|'(?:[^']|'')+'|[^\s().,;""'`\[]+)";

    private const string QualifiedName =
        @"(?:(?<schema>" + Identifier + @")\s*\.\s*)?(?<name>" + Identifier + ")";

    private const string IfNotExists = @"(?:IF\s+NOT\s+EXISTS\s+)?";

    private static readonly Regex Pragma = new(
        @"^PRAGMA\s+" + QualifiedName, Opts );

    private static readonly Regex Create = new(
        @"^CREATE\s+(?:TEMP(?:ORARY)?\s+)?(?<kind>TABLE|VIRTUAL\s+TABLE|UNIQUE\s+INDEX|INDEX|VIEW|TRIGGER)\s+" +
        IfNotExists + QualifiedName, Opts );

    private static readonly Regex AlterTable = new(
        @"^ALTER\s+TABLE\s+" + QualifiedName, Opts );

    private static readonly Regex Drop = new(
        @"^DROP\s+(?<kind>TABLE|INDEX|VIEW|TRIGGER)\s+(?:IF\s+EXISTS\s+)?" + QualifiedName, Opts );

    private static readonly Regex SetSequence = new(
        @"^(?:DELETE\s+FROM|INSERT\s+INTO|UPDATE)\s+(?:main\s*\.\s*)?""?sqlite_sequence\b", Opts );

    private static readonly Regex Whitespace = new( @"\s+", RegexOptions.Compiled );

    public static ClassifiedStatement Classify( string statement )
    {
        ArgumentNullException.ThrowIfNull( statement );

        var head = SqliteLexer.TrimLeading( statement );

        Match m;

        if ( (m = Create.Match( head )).Success )
        {
            var kind = KindWord( m ) switch
            {
                "TABLE" => SqliteStatementKind.CreateTable,
                "VIRTUAL TABLE" => SqliteStatementKind.CreateVirtualTable,
                "INDEX" => SqliteStatementKind.CreateIndex,
                "UNIQUE INDEX" => SqliteStatementKind.CreateUniqueIndex,
                "VIEW" => SqliteStatementKind.CreateView,
                _ => SqliteStatementKind.CreateTrigger
            };
            return Named( kind, m );
        }

        if ( (m = Drop.Match( head )).Success )
        {
            var kind = KindWord( m ) switch
            {
                "TABLE" => SqliteStatementKind.DropTable,
                "INDEX" => SqliteStatementKind.DropIndex,
                "VIEW" => SqliteStatementKind.DropView,
                _ => SqliteStatementKind.DropTrigger
            };
            return Named( kind, m );
        }

        if ( (m = AlterTable.Match( head )).Success )
            return Named( SqliteStatementKind.AlterTable, m );

        if ( (m = Pragma.Match( head )).Success )
            return Named( SqliteStatementKind.Pragma, m );

        if ( SetSequence.IsMatch( head ) )
            return new ClassifiedStatement( SqliteStatementKind.SetSequence, null, "sqlite_sequence", statement );

        return new ClassifiedStatement( SqliteStatementKind.Unknown, null, null, statement );

        ClassifiedStatement Named( SqliteStatementKind kind, Match match ) => new(
            kind,
            match.Groups["schema"].Success ? Unquote( match.Groups["schema"].Value ) : null,
            Unquote( match.Groups["name"].Value ),
            statement );
    }

    private static string KindWord( Match m ) =>
        Whitespace.Replace( m.Groups["kind"].Value, " " ).ToUpperInvariant();

    private static string Unquote( string identifier )
    {
        if ( identifier.Length < 2 )
            return identifier;

        var inner = identifier[1..^1];

        return identifier[0] switch
        {
            '[' => inner,
            '"' => inner.Replace( "\"\"", "\"" ),
            '`' => inner.Replace( "``", "`" ),
            '\'' => inner.Replace( "''", "'" ),
            _ => identifier
        };
    }
}
