using System.Text.RegularExpressions;
using static Hyperbee.Migrations.Providers.MySql.Squash.MySqlSnapshot;

namespace Hyperbee.Migrations.Providers.MySql.Squash;

/// <summary>Writes the statements that turn one schema into another.</summary>
/// <remarks>
/// The provider runs the script and compares the result, so a change that MySQL refuses, or
/// that this class does not see, stops the squash.
/// </remarks>
internal static class MySqlSquashScript
{
    // What a statement of one kind may use comes earlier.
    private static readonly string[] ProgramKinds = ["FUNCTION", "PROCEDURE", "VIEW", "TRIGGER", "EVENT"];

    private static readonly Regex CharacterSet = new( @"\b(CHARSET|COLLATE)=\w+", RegexOptions.Compiled );

    public static string Difference( MySqlSnapshot before, MySqlSnapshot after )
    {
        if ( before.DatabaseOptions != after.DatabaseOptions )
            throw new MigrationException( "The range changes the character set or collation of the database itself. A squash cannot carry that." );

        if ( !before.Accounts.SetEquals( after.Accounts ) )
            throw new MigrationException(
                "The range changes accounts or privileges. A squash cannot carry those, because the password cannot be read back. " +
                "Create accounts outside the migrations, or leave that migration out of the range." );

        var statements = new List<string>();

        var (dropped, created) = Changed( before, after );

        foreach ( var kind in Enumerable.Reverse( ProgramKinds ) )
            statements.AddRange( dropped.Where( program => program.Kind == kind ).Select( Drop ) );

        var tables = Tables( before, after ).ToArray();
        var sequences = created.Where( program => program.Kind == "SEQUENCE" ).Select( program => program.Sql ).ToArray();

        // A changed sequence cannot be dropped while a column uses it, so it is altered in place.
        foreach ( var program in dropped.Where( program => program.Kind == "SEQUENCE" ) )
        {
            if ( after.Programs.Any( other => other.Kind == program.Kind && other.Name == program.Name ) )
                throw new MigrationException( $"The range changes the sequence `{program.Name}`. A squash can only create or drop one." );
        }

        statements.AddRange( sequences );

        if ( tables.Length > 0 )
        {
            // Tables may refer to each other in any order.
            statements.Add( "SET foreign_key_checks = 0" );
            statements.AddRange( tables );
            statements.Add( "SET foreign_key_checks = DEFAULT" );
        }

        statements.AddRange( dropped.Where( program => program.Kind == "SEQUENCE" ).Select( Drop ) );

        foreach ( var kind in ProgramKinds )
        {
            var programs = created.Where( program => program.Kind == kind ).ToList();

            foreach ( var program in kind == "VIEW" ? InOrderOfUse( programs ) : programs )
            {
                var mode = program.SqlMode != null && program.SqlMode != after.DefaultSqlMode;
                var zone = program.TimeZone != null && program.TimeZone != "SYSTEM";

                if ( mode )
                    statements.Add( $"SET SESSION sql_mode = '{program.SqlMode}'" );
                if ( zone )
                    statements.Add( $"SET SESSION time_zone = '{program.TimeZone}'" );

                statements.Add( program.Sql );

                if ( mode )
                    statements.Add( "SET SESSION sql_mode = DEFAULT" );
                if ( zone )
                    statements.Add( "SET SESSION time_zone = DEFAULT" );
            }
        }

        return string.Concat( statements.Select( Terminate ) ).TrimEnd() is { Length: > 0 } script ? script + "\n" : "";
    }

    private static (List<MySqlProgram> Dropped, List<MySqlProgram> Created) Changed( MySqlSnapshot before, MySqlSnapshot after )
    {
        // A new trigger fires last, so to keep the order all of them are made again.
        var sameTriggers = before.Programs.Where( IsTrigger ).SequenceEqual( after.Programs.Where( IsTrigger ) );

        return (Without( before, after ), Without( after, before ));

        List<MySqlProgram> Without( MySqlSnapshot from, MySqlSnapshot other ) =>
            from.Programs.Where( program => IsTrigger( program ) ? !sameTriggers : !other.Programs.Contains( program ) ).ToList();

        static bool IsTrigger( MySqlProgram program ) => program.Kind == "TRIGGER";
    }

    // A view may use another one. The name in quotes is enough to tell.
    private static IEnumerable<MySqlProgram> InOrderOfUse( List<MySqlProgram> views )
    {
        while ( views.Count > 0 )
        {
            var next = views.FirstOrDefault( view => !views.Any( other => other != view && view.Sql.Contains( Quote( other.Name ) ) ) ) ?? views[0];
            views.Remove( next );
            yield return next;
        }
    }

    private static IEnumerable<string> Tables( MySqlSnapshot before, MySqlSnapshot after )
    {
        var changed = after.Tables
            .Where( table => before.Tables.TryGetValue( table.Key, out var old ) && old.Comparable() != table.Value.Comparable() )
            .Select( table => (Name: Quote( table.Key ), Old: before.Tables[table.Key], New: table.Value) )
            .ToArray();

        foreach ( var (name, old, current) in changed )
        {
            var keys = Missing( old, current, MySqlTable.Kind.ForeignKey ).Select( key => $"DROP FOREIGN KEY {Quote( key.Name )}" ).ToArray();
            if ( keys.Length > 0 )
                yield return Alter( name, keys );
        }

        foreach ( var name in before.Tables.Keys.Except( after.Tables.Keys ) )
            yield return $"DROP TABLE {Quote( name )}";

        foreach ( var (name, old, current) in changed )
        {
            foreach ( var statement in Change( name, old, current ) )
                yield return statement;
        }

        foreach ( var (name, table) in after.Tables )
        {
            if ( !before.Tables.TryGetValue( name, out var old ) )
                yield return table.Create();
            else if ( table.Rows == 0 && table.AutoIncrement != null && table.AutoIncrement != old.AutoIncrement )
                yield return $"ALTER TABLE {Quote( name )} AUTO_INCREMENT = {table.AutoIncrement}";
        }

        foreach ( var (name, old, current) in changed )
        {
            var keys = Missing( current, old, MySqlTable.Kind.ForeignKey ).Select( key => $"ADD {key.Sql}" ).ToArray();
            if ( keys.Length > 0 )
                yield return Alter( name, keys );
        }
    }

    private static IEnumerable<string> Change( string name, MySqlTable old, MySqlTable current )
    {
        if ( Missing( old, current, MySqlTable.Kind.Other ).Concat( Missing( current, old, MySqlTable.Kind.Other ) ).FirstOrDefault() is { } other )
            throw new MigrationException( $"The range changes {other.Sql} of the table {name}. A squash cannot carry that." );

        if ( old.Partitions.Length > 0 && current.Partitions.Length == 0 )
            yield return Alter( name, ["REMOVE PARTITIONING"] );

        if ( old.Options != current.Options )
        {
            var noComment = old.Options.Contains( " COMMENT=" ) && !current.Options.Contains( " COMMENT=" ) ? " COMMENT=''" : "";
            yield return Alter( name, [current.Options + noComment] );
        }

        var clauses = new List<string>();

        clauses.AddRange( Missing( old, current, MySqlTable.Kind.Check ).Select( check => $"DROP CONSTRAINT {Quote( check.Name )}" ) );
        clauses.AddRange( Missing( old, current, MySqlTable.Kind.PrimaryKey ).Select( _ => "DROP PRIMARY KEY" ) );
        clauses.AddRange( Missing( old, current, MySqlTable.Kind.Key ).Select( key => $"DROP KEY {Quote( key.Name )}" ) );
        clauses.AddRange( Columns( old, current ) );
        clauses.AddRange( new[] { MySqlTable.Kind.PrimaryKey, MySqlTable.Kind.Key, MySqlTable.Kind.Check }
            .SelectMany( kind => Missing( current, old, kind ) )
            .Select( definition => $"ADD {definition.Sql}" ) );

        if ( clauses.Count > 0 )
            yield return Alter( name, clauses );

        if ( current.Partitions.Length > 0 && current.Partitions != old.Partitions )
            yield return Alter( name, [current.Partitions] );
    }

    private static IEnumerable<string> Columns( MySqlTable old, MySqlTable current )
    {
        // A column that has the character set of the table does not say so.
        var all = Charset( old ) != Charset( current );

        var oldColumns = old.Of( MySqlTable.Kind.Column ).ToDictionary( column => column.Name, column => column.Sql, StringComparer.OrdinalIgnoreCase );
        var newNames = new HashSet<string>( current.ColumnNames, StringComparer.OrdinalIgnoreCase );
        var order = old.ColumnNames.Where( newNames.Contains ).ToList();

        foreach ( var column in oldColumns.Keys.Where( column => !newNames.Contains( column ) ) )
            yield return $"DROP COLUMN {Quote( column )}";

        var previous = "";
        var i = 0;

        foreach ( var column in current.Of( MySqlTable.Kind.Column ) )
        {
            var position = i == 0 ? " FIRST" : $" AFTER {Quote( previous )}";

            if ( !oldColumns.TryGetValue( column.Name, out var definition ) )
            {
                yield return $"ADD COLUMN {column.Sql}{(i == order.Count ? "" : position)}";
                order.Insert( i, column.Name );
            }
            else if ( !string.Equals( order[i], column.Name, StringComparison.OrdinalIgnoreCase ) )
            {
                yield return $"MODIFY COLUMN {column.Sql}{position}";
                order.RemoveAll( name => string.Equals( name, column.Name, StringComparison.OrdinalIgnoreCase ) );
                order.Insert( i, column.Name );
            }
            else if ( all || definition != column.Sql )
            {
                yield return $"MODIFY COLUMN {column.Sql}";
            }

            previous = column.Name;
            i++;
        }

        static string Charset( MySqlTable table ) => string.Join( " ", CharacterSet.Matches( table.Options ).Cast<Match>() );
    }

    private static IEnumerable<MySqlTable.Definition> Missing( MySqlTable from, MySqlTable other, MySqlTable.Kind kind ) =>
        from.Of( kind ).Except( other.Of( kind ) );

    private static string Alter( string table, IEnumerable<string> clauses ) =>
        $"ALTER TABLE {table}\n  {string.Join( ",\n  ", clauses )}";

    private static string Drop( MySqlProgram program ) => $"DROP {program.Kind} {Quote( program.Name )}";

    // A comment at the end of a routine would hide the semicolon.
    private static string Terminate( string statement )
    {
        var last = statement[(statement.LastIndexOf( '\n' ) + 1)..];
        return statement + (last.Contains( "--" ) || last.Contains( "#" ) ? "\n;\n\n" : ";\n\n");
    }
}
