using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>One row of <c>sqlite_schema</c>.</summary>
/// <param name="Type"><c>table</c>, <c>index</c>, <c>view</c> or <c>trigger</c>.</param>
/// <param name="Name">The object's name.</param>
/// <param name="Sql">The statement that creates it, without a terminating semicolon.</param>
public sealed record SqliteSchemaObject( string Type, string Name, string Sql )
{
    /// <summary>The table or view an index or trigger belongs to; its own name otherwise.</summary>
    public string Owner { get; init; } = Name;
}

/// <summary>
/// What a squash has to reproduce: the schema objects, the <c>AUTOINCREMENT</c> counters,
/// and the two header values a database file carries for its application.
/// </summary>
public sealed record SqliteSchemaSnapshot
{
    /// <summary>The objects in the order SQLite created them.</summary>
    public IReadOnlyList<SqliteSchemaObject> Objects { get; init; } = [];

    /// <summary>The highest key each <c>AUTOINCREMENT</c> table has handed out.</summary>
    public IReadOnlyDictionary<string, long> Sequences { get; init; } = new Dictionary<string, long>();

    /// <summary>
    /// Rows per table. Never emitted; it is how the strategy notices that the squashed
    /// migrations wrote data the squash will not reproduce.
    /// </summary>
    public IReadOnlyDictionary<string, long> RowCounts { get; init; } = new Dictionary<string, long>();

    /// <summary><c>PRAGMA user_version</c>.</summary>
    public long UserVersion { get; init; }

    /// <summary><c>PRAGMA application_id</c>.</summary>
    public long ApplicationId { get; init; }

    /// <summary>
    /// Reads the snapshot of the <c>main</c> database behind <paramref name="connection"/>.
    /// </summary>
    /// <param name="excludedTables">
    /// Tables to leave out, with everything attached to them. Pass the provider's own
    /// ledger, lock and replaces tables: SQLite has no schemas, so they share the file
    /// with the application's tables, and a squash that created them would collide with
    /// the ones the runner has already made.
    /// </param>
    public static async Task<SqliteSchemaSnapshot> ReadAsync(
        SqliteConnection connection,
        IEnumerable<string> excludedTables,
        CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( connection );
        ArgumentNullException.ThrowIfNull( excludedTables );

        // SQLite compares object names without regard to case
        var excluded = new HashSet<string>( excludedTables, StringComparer.OrdinalIgnoreCase );

        // A virtual table keeps its data in "shadow" tables that its module creates.
        // Creating the virtual table creates them; replaying their definitions as well
        // would fail.
        var countedTables = new List<string>();
        await foreach ( var row in QueryAsync( connection,
            "SELECT name, type FROM pragma_table_list WHERE schema = 'main'", cancellationToken ).ConfigureAwait( false ) )
        {
            switch ( row.GetString( 1 ) )
            {
                case "shadow":
                    excluded.Add( row.GetString( 0 ) );
                    break;
                case "table":
                case "virtual":
                    countedTables.Add( row.GetString( 0 ) );
                    break;
            }
        }

        // An index SQLite made for a UNIQUE or PRIMARY KEY constraint has no SQL of its
        // own, and names starting `sqlite_` are reserved for the engine.
        var objects = new List<SqliteSchemaObject>();
        var hasSequences = false;
        await foreach ( var row in QueryAsync( connection,
            "SELECT type, name, tbl_name, sql FROM main.sqlite_schema WHERE sql IS NOT NULL ORDER BY rowid",
            cancellationToken ).ConfigureAwait( false ) )
        {
            var name = row.GetString( 1 );

            if ( name.StartsWith( "sqlite_", StringComparison.OrdinalIgnoreCase ) )
            {
                hasSequences |= string.Equals( name, "sqlite_sequence", StringComparison.OrdinalIgnoreCase );
                continue;
            }

            if ( excluded.Contains( name ) || excluded.Contains( row.GetString( 2 ) ) )
                continue;

            objects.Add( new SqliteSchemaObject( row.GetString( 0 ), name, row.GetString( 3 ) ) { Owner = row.GetString( 2 ) } );
        }

        var sequences = new SortedDictionary<string, long>( StringComparer.OrdinalIgnoreCase );
        if ( hasSequences )
        {
            await foreach ( var row in QueryAsync( connection,
                "SELECT name, seq FROM main.sqlite_sequence", cancellationToken ).ConfigureAwait( false ) )
            {
                if ( !excluded.Contains( row.GetString( 0 ) ) )
                    sequences[row.GetString( 0 )] = row.GetInt64( 1 );
            }
        }

        var rowCounts = new SortedDictionary<string, long>( StringComparer.OrdinalIgnoreCase );
        foreach ( var table in countedTables )
        {
            if ( excluded.Contains( table ) || table.StartsWith( "sqlite_", StringComparison.OrdinalIgnoreCase ) )
                continue;

            rowCounts[table] = await ScalarAsync( connection,
                $"SELECT count(*) FROM main.{QuoteIdentifier( table )}", cancellationToken ).ConfigureAwait( false );
        }

        return new SqliteSchemaSnapshot
        {
            Objects = objects,
            Sequences = sequences,
            RowCounts = rowCounts,
            UserVersion = await ScalarAsync( connection, "PRAGMA main.user_version", cancellationToken ).ConfigureAwait( false ),
            ApplicationId = await ScalarAsync( connection, "PRAGMA main.application_id", cancellationToken ).ConfigureAwait( false )
        };
    }

    internal static string QuoteIdentifier( string name ) => $"\"{name.Replace( "\"", "\"\"" )}\"";

    internal static string QuoteLiteral( string value ) => $"'{value.Replace( "'", "''" )}'";

    private static async IAsyncEnumerable<SqliteDataReader> QueryAsync(
        SqliteConnection connection,
        string sql,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;

        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            yield return reader;
    }

    private static async Task<long> ScalarAsync( SqliteConnection connection, string sql, CancellationToken cancellationToken )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return (long) await command.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false );
    }
}
