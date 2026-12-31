using System.Text.RegularExpressions;

namespace Hyperbee.Migrations.Providers.MySql.Squash;

/// <summary>A table as <c>SHOW CREATE TABLE</c> writes it, which is one definition per line.</summary>
internal sealed class MySqlTable
{
    internal enum Kind { Column, PrimaryKey, Key, ForeignKey, Check, Other }

    internal sealed record Definition( Kind Kind, string Name, string Sql );

    private const string Name = "`((?:[^`]|``)+)`";

    private static readonly (Kind Kind, Regex Pattern)[] Patterns =
    [
        (Kind.Column, new( $"^{Name} ", RegexOptions.Compiled )),
        (Kind.PrimaryKey, new( "^(PRIMARY KEY)", RegexOptions.Compiled )),
        (Kind.Key, new( $"^(?:[A-Z]+ )?KEY {Name}", RegexOptions.Compiled )),
        (Kind.ForeignKey, new( $"^CONSTRAINT {Name} FOREIGN KEY", RegexOptions.Compiled )),
        (Kind.Check, new( $"^CONSTRAINT {Name} CHECK", RegexOptions.Compiled )),
        (Kind.Other, new( "^(PERIOD FOR .*)", RegexOptions.Compiled ))
    ];

    private static readonly Regex AutoIncrementOption = new( @" AUTO_INCREMENT=(\d+)", RegexOptions.Compiled );

    private readonly string _head;

    public IReadOnlyList<Definition> Definitions { get; }

    /// <summary>Such as <c>ENGINE=InnoDB DEFAULT CHARSET=utf8mb4</c>, without the next automatic value.</summary>
    public string Options { get; }

    /// <summary>The <c>PARTITION BY</c> clause, or nothing.</summary>
    public string Partitions { get; }

    /// <summary>The next automatic value, if it is not 1.</summary>
    public string AutoIncrement { get; }

    public long Rows { get; }

    public IEnumerable<string> ColumnNames => Of( Kind.Column ).Select( column => column.Name );

    public MySqlTable( string createTable, long rows )
    {
        var lines = createTable.Split( '\n' );
        var end = Array.FindIndex( lines, line => line.StartsWith( ")", StringComparison.Ordinal ) );

        _head = lines[0];
        Rows = rows;

        var definitions = new List<Definition>();
        foreach ( var line in lines[1..end] )
        {
            var sql = line.Trim().TrimEnd( ',' );
            var (kind, pattern) = Patterns.FirstOrDefault( entry => entry.Pattern.IsMatch( sql ) );

            if ( pattern == null )
                throw new MigrationException( $"The squash does not know this part of a table definition: {sql}" );

            definitions.Add( new Definition( kind, pattern.Match( sql ).Groups[1].Value.Replace( "``", "`" ), sql ) );
        }

        Definitions = definitions;

        var options = lines[end][1..].Trim();
        var autoIncrement = AutoIncrementOption.Match( " " + options );
        AutoIncrement = autoIncrement.Success ? autoIncrement.Groups[1].Value : null;
        Options = AutoIncrementOption.Replace( " " + options, "", 1 ).Trim();
        Partitions = string.Join( "\n", lines[(end + 1)..] ).Trim();
    }

    public IEnumerable<Definition> Of( Kind kind ) => Definitions.Where( definition => definition.Kind == kind );

    /// <summary>The <c>CREATE TABLE</c> statement.</summary>
    public string Create()
    {
        // With rows in the table, the value comes from them, and the squash does not carry rows.
        var autoIncrement = AutoIncrement != null && Rows == 0 ? $" AUTO_INCREMENT={AutoIncrement}" : "";
        return Render( Definitions, autoIncrement );
    }

    /// <summary>What must be equal in two tables that are the same. The order of keys does not matter.</summary>
    public string Comparable() =>
        Render( Of( Kind.Column ).Concat( Definitions.Where( definition => definition.Kind != Kind.Column ).OrderBy( definition => definition.Sql, StringComparer.Ordinal ) ), "" );

    private string Render( IEnumerable<Definition> definitions, string autoIncrement ) =>
        $"{_head}\n  {string.Join( ",\n  ", definitions.Select( definition => definition.Sql ) )}\n) {Options}{autoIncrement}" +
        (Partitions.Length > 0 ? $"\n{Partitions}" : "");
}
