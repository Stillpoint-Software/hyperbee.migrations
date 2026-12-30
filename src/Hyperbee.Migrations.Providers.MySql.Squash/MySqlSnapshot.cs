using System.Globalization;
using System.Text;
using MySqlConnector;

namespace Hyperbee.Migrations.Providers.MySql.Squash;

/// <summary>A view, routine, trigger, event or sequence, and the settings that it was created with.</summary>
internal sealed record MySqlProgram( string Kind, string Name, string Sql, string SqlMode, string TimeZone, string Collation );

/// <summary>What a scratch database contains, in the words of <c>SHOW CREATE</c>.</summary>
internal sealed class MySqlSnapshot
{
    public SortedDictionary<string, MySqlTable> Tables { get; } = new( StringComparer.Ordinal );

    /// <summary>Triggers are in the order in which they fire.</summary>
    public List<MySqlProgram> Programs { get; } = [];

    /// <summary>The mode of a new session. Only another one has to be in the script.</summary>
    public string DefaultSqlMode { get; private set; }

    /// <summary>The character set and collation of the database.</summary>
    public string DatabaseOptions { get; private set; }

    /// <summary>The accounts of the server, and what they may do in the database.</summary>
    public HashSet<string> Accounts { get; } = [];

    private MySqlSnapshot()
    {
    }

    public static async Task<MySqlSnapshot> ReadAsync( MySqlConnection connection, CancellationToken cancellationToken )
    {
        var snapshot = new MySqlSnapshot();

        // Quotes in the output depend on the mode of the session.
        await QueryAsync( "SET SESSION sql_mode = ''" ).ConfigureAwait( false );

        var settings = (await QueryAsync( "SELECT @@GLOBAL.sql_mode, CONCAT(@@character_set_database, ' ', @@collation_database), CURRENT_USER()" ).ConfigureAwait( false ))[0];
        snapshot.DefaultSqlMode = settings[0];
        snapshot.DatabaseOptions = settings[1];

        var at = settings[2].LastIndexOf( '@' );
        var definer = $" DEFINER={Quote( settings[2][..at] )}@{Quote( settings[2][(at + 1)..] )}";

        foreach ( var row in await QueryAsync( "SELECT table_name, table_type FROM information_schema.tables WHERE table_schema = DATABASE()" ).ConfigureAwait( false ) )
        {
            var name = row[0];

            switch ( row[1] )
            {
                case "VIEW":
                    await AddAsync( "VIEW", name, 1 ).ConfigureAwait( false );
                    break;
                case "SEQUENCE":
                    await AddAsync( "SEQUENCE", name, 1 ).ConfigureAwait( false );
                    break;
                default:
                    var create = (await QueryAsync( $"SHOW CREATE TABLE {Quote( name )}" ).ConfigureAwait( false ))[0][1];
                    var rows = (await QueryAsync( $"SELECT COUNT(*) FROM {Quote( name )}" ).ConfigureAwait( false ))[0][0];
                    snapshot.Tables[name] = new MySqlTable( Localize( create ), long.Parse( rows, CultureInfo.InvariantCulture ) );
                    break;
            }
        }

        foreach ( var row in await QueryAsync( "SELECT routine_type, routine_name FROM information_schema.routines WHERE routine_schema = DATABASE() ORDER BY routine_type, routine_name" ).ConfigureAwait( false ) )
        {
            if ( row[0] is not ("FUNCTION" or "PROCEDURE") )
                throw new MigrationException( $"The squash cannot carry the {row[0].ToLowerInvariant()} `{row[1]}`." );

            await AddAsync( row[0], row[1], 2 ).ConfigureAwait( false );
        }

        foreach ( var row in await QueryAsync(
            "SELECT trigger_name FROM information_schema.triggers WHERE trigger_schema = DATABASE() " +
            "ORDER BY event_object_table, action_timing, event_manipulation, action_order" ).ConfigureAwait( false ) )
            await AddAsync( "TRIGGER", row[0], 2 ).ConfigureAwait( false );

        foreach ( var row in await QueryAsync( "SELECT event_name FROM information_schema.events WHERE event_schema = DATABASE() ORDER BY event_name" ).ConfigureAwait( false ) )
            await AddAsync( "EVENT", row[0], 3 ).ConfigureAwait( false );

        foreach ( var row in await QueryAsync(
            """
            SELECT CONCAT(user, '@', host) FROM mysql.user
            UNION SELECT CONCAT_WS(' ', grantee, privilege_type) FROM information_schema.schema_privileges WHERE table_schema = DATABASE()
            UNION SELECT CONCAT_WS(' ', grantee, privilege_type, table_name) FROM information_schema.table_privileges WHERE table_schema = DATABASE()
            UNION SELECT CONCAT_WS(' ', grantee, privilege_type, table_name, column_name) FROM information_schema.column_privileges WHERE table_schema = DATABASE()
            """ ).ConfigureAwait( false ) )
            snapshot.Accounts.Add( row[0] );

        return snapshot;

        // MySQL keeps the semicolon of a script as part of the body.
        async Task AddAsync( string kind, string name, int column )
        {
            await using var command = new MySqlCommand( $"SHOW CREATE {kind} {Quote( name )}", connection );
            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
            await reader.ReadAsync( cancellationToken ).ConfigureAwait( false );

            var columns = Enumerable.Range( 0, reader.FieldCount ).ToDictionary( reader.GetName, i => i, StringComparer.OrdinalIgnoreCase );

            snapshot.Programs.Add( new MySqlProgram(
                kind, name, Localize( reader.GetString( column ) ).TrimEnd( ' ', '\t', '\r', '\n', ';' ), Setting( "sql_mode" ), Setting( "time_zone" ), Setting( "collation_connection" ) ) );

            string Setting( string setting ) => columns.TryGetValue( setting, out var i ) ? reader.GetString( i ) : null;
        }

        // Without the scratch database's name, and without a definer who is just the one who
        // ran the migrations.
        string Localize( string sql )
        {
            sql = sql.Replace( Quote( connection.Database ) + ".", "" );

            // A routine made with ANSI_QUOTES comes back with double quotes.
            foreach ( var text in new[] { definer, definer.Replace( '`', '"' ) } )
            {
                var i = sql.IndexOf( text, StringComparison.Ordinal );
                var arguments = sql.IndexOf( '(' );
                if ( i >= 0 && (arguments < 0 || i < arguments) )
                    return sql.Remove( i, text.Length );
            }

            return sql;
        }

        async Task<List<string[]>> QueryAsync( string sql )
        {
            await using var command = new MySqlCommand( sql, connection );
            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );

            var rows = new List<string[]>();
            while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                rows.Add( Enumerable.Range( 0, reader.FieldCount ).Select( i => Convert.ToString( reader.GetValue( i ), CultureInfo.InvariantCulture ) ).ToArray() );

            return rows;
        }
    }

    /// <summary>The objects that differ, or nothing.</summary>
    public static string Compare( MySqlSnapshot original, MySqlSnapshot squashed )
    {
        var (expected, actual) = (original.Objects(), squashed.Objects());
        var result = new StringBuilder();

        foreach ( var name in expected.Keys.Union( actual.Keys ) )
        {
            if ( expected.GetValueOrDefault( name ) != actual.GetValueOrDefault( name ) )
                result.Append( $"-- {name}, from the original migrations --\n{expected.GetValueOrDefault( name, "(missing)" )}\n" )
                    .Append( $"-- {name}, from the squash --\n{actual.GetValueOrDefault( name, "(missing)" )}\n" );
        }

        return result.ToString();
    }

    private Dictionary<string, string> Objects()
    {
        var objects = Programs.ToDictionary( program => $"{program.Kind} {program.Name}", program => program.ToString() );

        foreach ( var (name, table) in Tables )
            objects.Add( $"TABLE {name}", table.Comparable() );

        objects.Add( "order of the triggers", string.Join( ", ", Programs.Where( program => program.Kind == "TRIGGER" ).Select( program => program.Name ) ) );
        return objects;
    }

    internal static string Quote( string name ) => $"`{name.Replace( "`", "``" )}`";
}
