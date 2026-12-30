using System.Text.RegularExpressions;
using Cassandra;

namespace Hyperbee.Migrations.Providers.Cassandra.Squash;

internal enum CqlObjectKind { Keyspace, Type, Function, Aggregate, Table, Index, View }

/// <summary>One object of the schema, as the CREATE statement that the server describes it with.</summary>
internal sealed record CqlObject( CqlObjectKind Kind, string Keyspace, string Name, string Statement )
{
    private const string Identifier = @"(?:""(?:[^""]|"""")+""|\w+)";

    private static readonly Regex Create = new(
        $@"^CREATE\s+(?:CUSTOM\s+)?(?<kind>KEYSPACE|TYPE|FUNCTION|AGGREGATE|TABLE|INDEX|MATERIALIZED\s+VIEW)\s+(?:IF\s+NOT\s+EXISTS\s+)?(?<name>{Identifier}(?:\.{Identifier})?)",
        RegexOptions.Compiled );

    private static readonly Regex WithOptions = new( @"\)\s+WITH\s+", RegexOptions.Compiled );
    // Not inside text: an even number of quotes follows.
    private static readonly Regex NextOption = new( @"\s+AND\s+(?=(?:[^']*'[^']*')*[^']*$)", RegexOptions.Compiled );

    /// <summary>The columns of a table, or the fields of a type: the name, and the rest of the line.</summary>
    public IReadOnlyList<(string Name, string Definition)> Columns { get; private init; } = [];

    /// <summary>The primary key of a table.</summary>
    public string PrimaryKey { get; private init; }

    /// <summary>The options of a table or a view, without the ones that have the default value.</summary>
    public IReadOnlyDictionary<string, string> Options { get; private init; } = new Dictionary<string, string>();

    public string Key => $"{Kind} {Name}";

    /// <param name="keyspace">The keyspace of the object, unquoted.</param>
    /// <param name="signature">The name that the server gives, which has the argument types of a function.</param>
    /// <param name="statement">The CREATE statement.</param>
    /// <param name="defaults">The options of a table that was created without any.</param>
    public static CqlObject Parse( string keyspace, string signature, string statement, IReadOnlyDictionary<string, string> defaults )
    {
        statement = statement.Replace( "\r", "" ).Trim().TrimEnd( ';' ).TrimEnd();

        var match = Create.Match( statement );
        if ( !match.Success )
            throw new MigrationException( $"The server describes an object that a squash cannot carry:\n{statement}" );

        var kind = match.Groups["kind"].Value is var word && word.StartsWith( "MATERIALIZED", StringComparison.Ordinal )
            ? CqlObjectKind.View
            : (CqlObjectKind) Enum.Parse( typeof( CqlObjectKind ), word, ignoreCase: true );
        var name = match.Groups["name"].Value;

        switch ( kind )
        {
            case CqlObjectKind.Index:
                name = $"{Quote( keyspace )}.{name}";
                break;

            // Functions can share a name and differ in the types of their arguments.
            case CqlObjectKind.Function or CqlObjectKind.Aggregate when signature.IndexOf( '(' ) is >= 0 and var start:
                name += signature[start..];
                break;

            case CqlObjectKind.Type:
                return new CqlObject( kind, keyspace, name, statement ) { Columns = Lines( statement ).Select( Split ).ToArray() };

            case CqlObjectKind.Table or CqlObjectKind.View:
                var options = ParseOptions( statement, out var head );
                var kept = options
                    .Where( option => !defaults.TryGetValue( option.Key, out var value ) || value != option.Value )
                    .ToDictionary( option => option.Key, option => option.Value );
                var parsed = new CqlObject( kind, keyspace, name, kept.Count == 0 ? head : $"{head} WITH {JoinOptions( kept )}" ) { Options = kept };

                return kind == CqlObjectKind.Table ? WithColumns( parsed, head ) : parsed;
        }

        return new CqlObject( kind, keyspace, name, statement );
    }

    private static CqlObject WithColumns( CqlObject table, string head )
    {
        const string keyStart = "PRIMARY KEY ";
        const string keySuffix = " PRIMARY KEY";

        var lines = Lines( head );
        var key = lines.Single( line => line.StartsWith( keyStart, StringComparison.Ordinal ) || line.EndsWith( keySuffix, StringComparison.Ordinal ) );

        return table with
        {
            PrimaryKey = key.StartsWith( keyStart, StringComparison.Ordinal ) ? key[keyStart.Length..] : $"({Split( key ).Name})",
            Columns = lines
                .Where( line => !line.StartsWith( keyStart, StringComparison.Ordinal ) )
                .Select( line => Split( line.EndsWith( keySuffix, StringComparison.Ordinal ) ? line[..^keySuffix.Length] : line ) )
                .ToArray()
        };
    }

    public static IReadOnlyDictionary<string, string> ParseOptions( string statement, out string head )
    {
        var with = WithOptions.Match( statement );
        head = with.Success ? statement[..(with.Index + 1)] : statement;

        return with.Success
            ? NextOption.Split( statement[(with.Index + with.Length)..] ).ToDictionary( OptionName, option => option )
            : new Dictionary<string, string>();
    }

    public static string JoinOptions( IEnumerable<KeyValuePair<string, string>> options ) =>
        string.Join( "\n    AND ", options.Select( option => option.Value ) );

    // The option is kept whole, `gc_grace_seconds = 100`, because one of them has no name and value.
    private static string OptionName( string option ) =>
        option.StartsWith( ClusteringOrder, StringComparison.Ordinal ) ? ClusteringOrder : option.Split( ' ' )[0];

    public const string ClusteringOrder = "CLUSTERING ORDER BY";

    // The server writes one column on each line.
    private static string[] Lines( string statement ) =>
        statement.Split( '\n' )[1..^1].Select( line => line.Trim().TrimEnd( ',' ) ).ToArray();

    private static (string Name, string Definition) Split( string line )
    {
        var name = Regex.Match( line, $"^{Identifier}" ).Value;
        return (name, line[name.Length..].Trim());
    }

    private static string Quote( string name ) =>
        Regex.IsMatch( name, "^[a-z][a-z0-9_]*$" ) ? name : $"\"{name.Replace( "\"", "\"\"" )}\"";
}

internal sealed record CassandraSnapshot( IReadOnlyList<CqlObject> Objects, IReadOnlyDictionary<string, string> Defaults, IReadOnlyDictionary<string, long> Rows )
{
    private const string Probe = "hyperbee_squash_defaults";

    public string Render() => string.Join( "\n\n", Objects.Select( item => $"{item.Statement};" ) );

    public static async Task<CassandraSnapshot> ReadAsync( ISession session, CassandraMigrationOptions options )
    {
        // A table without options tells which values are the defaults of this server. The squash
        // leaves them out, so that it stays readable and runs on servers that lack some of them.
        await session.ExecuteAsync( new SimpleStatement( $"CREATE KEYSPACE {Probe} WITH replication = {{'class': 'SimpleStrategy', 'replication_factor': 1}}" ) ).ConfigureAwait( false );
        await session.ExecuteAsync( new SimpleStatement( $"CREATE TABLE {Probe}.t (id int PRIMARY KEY)" ) ).ConfigureAwait( false );

        var rows = (await session.ExecuteAsync( new SimpleStatement( "DESCRIBE SCHEMA" ) ).ConfigureAwait( false ))
            .Select( row => (Keyspace: Unquote( row.GetValue<string>( "keyspace_name" ) ), Name: row.GetValue<string>( "name" ), Statement: row.GetValue<string>( "create_statement" )) )
            .ToArray();

        await session.ExecuteAsync( new SimpleStatement( $"DROP KEYSPACE {Probe}" ) ).ConfigureAwait( false );

        var defaults = CqlObject.ParseOptions( rows.Single( row => row.Keyspace == Probe && row.Name == "t" ).Statement.Trim().TrimEnd( ';' ), out _ );

        var objects = rows
            .Where( row => row.Keyspace != Probe && !IsLedger( row.Keyspace, row.Name, options ) )
            // ScyllaDB creates this table itself for each one that has change data capture.
            .Where( row => !row.Name.Trim( '"' ).EndsWith( "_scylla_cdc_log", StringComparison.Ordinal ) )
            .Select( row => CqlObject.Parse( row.Keyspace, row.Name, row.Statement, defaults ) )
            .ToArray();

        var counts = new Dictionary<string, long>();

        foreach ( var table in objects.Where( item => item.Kind == CqlObjectKind.Table ) )
            counts[table.Name] = (await session.ExecuteAsync( new SimpleStatement( $"SELECT count(*) FROM {table.Name}" ) ).ConfigureAwait( false )).First().GetValue<long>( 0 );

        return new CassandraSnapshot( objects, defaults, counts );
    }

    // The runner creates its keyspace before the squash runs, but an application may keep its
    // own tables there too.
    private static bool IsLedger( string keyspace, string name, CassandraMigrationOptions options ) =>
        keyspace == options.Keyspace && Unquote( name ) is var unquoted
        && (unquoted == options.Keyspace || unquoted == options.TableName || unquoted == options.LockName);

    private static string Unquote( string name ) =>
        name.Length > 1 && name[0] == '"' && name[^1] == '"' ? name[1..^1].Replace( "\"\"", "\"" ) : name;
}
