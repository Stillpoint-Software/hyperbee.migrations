namespace Hyperbee.Migrations.Providers.Cassandra.Squash;

/// <summary>Writes the statements that turn one schema into another.</summary>
internal static class CassandraSquashScript
{
    public static string Difference( CassandraSnapshot before, CassandraSnapshot after )
    {
        var old = before.Objects.ToDictionary( item => item.Key );
        var current = after.Objects.ToDictionary( item => item.Key );

        var added = after.Objects.Where( item => !old.ContainsKey( item.Key ) ).ToArray();
        var changed = after.Objects.Where( item => old.TryGetValue( item.Key, out var was ) && was.Statement != item.Statement ).ToArray();

        // Dropping a keyspace drops everything in it.
        var gone = before.Objects
            .Where( item => item.Kind == CqlObjectKind.Keyspace && !current.ContainsKey( item.Key ) )
            .Select( item => item.Keyspace )
            .ToHashSet();
        var removed = before.Objects
            .Where( item => !current.ContainsKey( item.Key ) && (item.Kind == CqlObjectKind.Keyspace || !gone.Contains( item.Keyspace )) )
            .Reverse()
            .ToArray();

        var statements = new List<string>();

        // Whatever depends on a table or a function goes first. It holds no data of its own, so
        // a changed one is made again.
        Drop( removed.Concat( changed ), CqlObjectKind.View, CqlObjectKind.Index, CqlObjectKind.Aggregate );
        Drop( removed, CqlObjectKind.Function );

        statements.AddRange( Changed( CqlObjectKind.Keyspace ).Select( item => $"ALTER{item.Statement["CREATE".Length..]}" ) );
        Create( added, CqlObjectKind.Keyspace );

        statements.AddRange( Changed( CqlObjectKind.Type ).SelectMany( item => AlterType( old[item.Key], item ) ) );
        Create( added, CqlObjectKind.Type );

        statements.AddRange( Changed( CqlObjectKind.Function ).Select( item => $"CREATE OR REPLACE{item.Statement["CREATE".Length..]}" ) );
        Create( added, CqlObjectKind.Function );
        Create( added.Concat( changed ), CqlObjectKind.Aggregate );

        statements.AddRange( Changed( CqlObjectKind.Table ).SelectMany( item => AlterTable( old[item.Key], item, after.Defaults ) ) );
        Create( added, CqlObjectKind.Table );
        Create( added.Concat( changed ), CqlObjectKind.View, CqlObjectKind.Index );

        Drop( removed, CqlObjectKind.Table, CqlObjectKind.Type, CqlObjectKind.Keyspace );

        return string.Join( "\n\n", statements.Select( statement => $"{statement};" ) );

        IEnumerable<CqlObject> Changed( CqlObjectKind kind ) => changed.Where( item => item.Kind == kind );

        void Create( IEnumerable<CqlObject> objects, params CqlObjectKind[] kinds ) =>
            statements.AddRange( kinds.SelectMany( kind => objects.Where( item => item.Kind == kind ) ).Select( item => item.Statement ) );

        void Drop( IEnumerable<CqlObject> objects, params CqlObjectKind[] kinds ) =>
            statements.AddRange( kinds.SelectMany( kind => objects.Where( item => item.Kind == kind ) )
                .Select( item => $"DROP {(item.Kind == CqlObjectKind.View ? "MATERIALIZED VIEW" : item.Kind.ToString().ToUpperInvariant())} {item.Name}" ) );
    }

    // A type can get new fields at its end. Nothing else about it can be changed.
    private static IEnumerable<string> AlterType( CqlObject before, CqlObject after )
    {
        if ( !before.Columns.SequenceEqual( after.Columns.Take( before.Columns.Count ) ) )
            throw Refuse( after, "the fields that it had" );

        return after.Columns.Skip( before.Columns.Count ).Select( field => $"ALTER TYPE {after.Name} ADD {field.Name} {field.Definition}" );
    }

    private static IEnumerable<string> AlterTable( CqlObject before, CqlObject after, IReadOnlyDictionary<string, string> defaults )
    {
        if ( before.PrimaryKey != after.PrimaryKey )
            throw Refuse( after, "the primary key" );

        if ( before.Options.GetValueOrDefault( CqlObject.ClusteringOrder ) != after.Options.GetValueOrDefault( CqlObject.ClusteringOrder ) )
            throw Refuse( after, "the clustering order" );

        var old = before.Columns.ToDictionary( column => column.Name, column => column.Definition );
        var current = after.Columns.ToDictionary( column => column.Name, column => column.Definition );

        foreach ( var (name, definition) in after.Columns )
        {
            if ( old.TryGetValue( name, out var was ) && was != definition )
                throw Refuse( after, $"the column `{name}` from `{was}` to `{definition}`" );
        }

        foreach ( var (name, _) in before.Columns.Where( column => !current.ContainsKey( column.Name ) ) )
            yield return $"ALTER TABLE {after.Name} DROP {name}";

        foreach ( var (name, definition) in after.Columns.Where( column => !old.ContainsKey( column.Name ) ) )
            yield return $"ALTER TABLE {after.Name} ADD {name} {definition}";

        var options = after.Options
            .Where( option => before.Options.GetValueOrDefault( option.Key ) != option.Value )
            .Concat( defaults.Where( option => before.Options.ContainsKey( option.Key ) && !after.Options.ContainsKey( option.Key ) ) )
            .ToArray();

        if ( options.Length > 0 )
            yield return $"ALTER TABLE {after.Name} WITH {CqlObject.JoinOptions( options )}";
    }

    private static MigrationException Refuse( CqlObject item, string what ) => new(
        $"The range changes {what} of the {item.Kind.ToString().ToLowerInvariant()} `{item.Name}`, which cannot be done in place. " +
        "Start the range at or before the migration that creates it." );
}
