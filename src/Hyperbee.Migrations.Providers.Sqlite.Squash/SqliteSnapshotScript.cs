using System.Globalization;
using System.Text;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// Turns snapshots into scripts: the script that takes one snapshot to another, and a
/// full rendering for comparing two databases.
/// </summary>
internal static class SqliteSnapshotScript
{
    private static readonly SqliteSchemaSnapshot Empty = new();

    /// <summary>
    /// The script that turns a database at <paramref name="before"/> into one at
    /// <paramref name="after"/>. With an empty <paramref name="before"/> it is the whole
    /// schema.
    /// </summary>
    /// <exception cref="MigrationException">
    /// A table exists on both sides with different definitions. SQLite cannot alter most
    /// of a table in place, and rebuilding it here would have to guess how its rows map
    /// across, so the squash is refused rather than guessed at.
    /// </exception>
    internal static string Difference( SqliteSchemaSnapshot before, SqliteSchemaSnapshot after )
    {
        var afterByKey = after.Objects.ToDictionary( Key );
        var beforeByKey = before.Objects.ToDictionary( Key );

        var changedTables = after.Objects
            .Where( o => o.Type == "table" && beforeByKey.TryGetValue( Key( o ), out var old ) && !SameSql( old, o ) )
            .Select( o => o.Name )
            .ToArray();

        if ( changedTables.Length > 0 )
            throw new MigrationException(
                $"The squashed range alters {changedTables.Length} table(s) that an earlier migration created: " +
                $"{string.Join( ", ", changedTables )}. A SQLite squash can add or remove tables but cannot alter one " +
                "that already exists. Start the range at or before the migration that creates the table." );

        // Everything that hangs off a table goes before the table, so that no DROP names
        // something a previous DROP already took with it.
        var drops = before.Objects
            .Where( o => !afterByKey.TryGetValue( Key( o ), out var kept ) || !SameSql( o, kept ) )
            .OrderByDescending( Rank )
            .Select( o => $"DROP {o.Type.ToUpperInvariant()} {SqliteSchemaSnapshot.QuoteIdentifier( o.Name )}" );

        // A changed view is dropped and created again, and dropping it takes its triggers too.
        var changedViews = new HashSet<string>(
            after.Objects
                .Where( o => o.Type == "view" && beforeByKey.TryGetValue( Key( o ), out var old ) && !SameSql( old, o ) )
                .Select( o => o.Name ),
            StringComparer.OrdinalIgnoreCase );

        var creates = after.Objects
            .Where( o => !beforeByKey.TryGetValue( Key( o ), out var old ) || !SameSql( old, o ) || changedViews.Contains( o.Owner ) )
            .OrderBy( Rank )
            .Select( o => o.Sql );

        return Join( drops.Concat( creates ).Concat( HeaderValues( before, after ) ).Concat( Sequences( before, after ) ) );
    }

    /// <summary>
    /// Everything in the snapshot, ordered by name rather than creation, so that two
    /// databases with the same schema render the same whatever order they were built in.
    /// </summary>
    internal static string Render( SqliteSchemaSnapshot snapshot )
    {
        var objects = snapshot.Objects
            .OrderBy( Rank )
            .ThenBy( o => o.Name, StringComparer.OrdinalIgnoreCase )
            .Select( o => o.Sql );

        return Join( objects.Concat( HeaderValues( Empty, snapshot ) ).Concat( Sequences( Empty, snapshot ) ) );
    }

    private static IEnumerable<string> HeaderValues( SqliteSchemaSnapshot before, SqliteSchemaSnapshot after )
    {
        if ( after.ApplicationId != before.ApplicationId )
            yield return $"PRAGMA application_id = {Number( after.ApplicationId )}";

        if ( after.UserVersion != before.UserVersion )
            yield return $"PRAGMA user_version = {Number( after.UserVersion )}";
    }

    // sqlite_sequence has no unique key, so a counter is replaced by deleting its row and
    // inserting another. SQLite removes the row itself when the table is dropped.
    private static IEnumerable<string> Sequences( SqliteSchemaSnapshot before, SqliteSchemaSnapshot after )
    {
        var changed = after.Sequences.Where( s => !before.Sequences.TryGetValue( s.Key, out var old ) || old != s.Value );

        foreach ( var (table, value) in changed.OrderBy( s => s.Key, StringComparer.OrdinalIgnoreCase ).Select( s => (s.Key, s.Value) ) )
        {
            var name = SqliteSchemaSnapshot.QuoteLiteral( table );

            if ( before.Sequences.ContainsKey( table ) )
                yield return $"DELETE FROM sqlite_sequence WHERE name = {name}";

            yield return $"INSERT INTO sqlite_sequence (name, seq) VALUES ({name}, {Number( value )})";
        }
    }

    private static string Join( IEnumerable<string> statements )
    {
        var sb = new StringBuilder();
        foreach ( var statement in statements )
            sb.Append( SqliteStatementSplitter.Terminate( statement ) ).Append( "\n\n" );
        return sb.ToString();
    }

    private static bool SameSql( SqliteSchemaObject a, SqliteSchemaObject b ) =>
        SqliteSnapshotCanonicalizer.CanonicalizeStatement( a.Sql ) == SqliteSnapshotCanonicalizer.CanonicalizeStatement( b.Sql );

    private static (string, string) Key( SqliteSchemaObject o ) => (o.Type, o.Name.ToUpperInvariant());

    private static int Rank( SqliteSchemaObject o ) => o.Type switch
    {
        "table" => 0,
        "index" => 1,
        "view" => 2,
        _ => 3
    };

    private static string Number( long value ) => value.ToString( CultureInfo.InvariantCulture );
}
