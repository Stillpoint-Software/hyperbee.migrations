using System.Text.RegularExpressions;
using Npgsql;

namespace Hyperbee.Migrations.Providers.Postgres.Squash;

/// <summary>Reads the schema of a CockroachDB database as statements. It has no <c>pg_dump</c>.</summary>
internal static class CockroachDbSchema
{
    private const string UserSchemas = "NOT IN ('crdb_internal', 'information_schema', 'pg_catalog', 'pg_extension')";

    private static readonly Regex CreateTable = new( @"\ACREATE TABLE (?<name>(""(?:[^""]|"""")+""|[^\s"".]+)(\.(""(?:[^""]|"""")+""|[^\s"".]+))*) \(\n", RegexOptions.Compiled );

    private static readonly Regex Index = new(
        @"\A\t(?<kind>(?:UNIQUE |INVERTED |VECTOR )?INDEX) (?<name>""(?:[^""]|"""")+""|\S+) (?<rest>\(.*[^(])\z", RegexOptions.Compiled );

    // SHOW CREATE lists the hidden key of a materialized view, which CREATE does not accept.
    private static readonly Regex HiddenKey = new( @"(\ACREATE MATERIALIZED VIEW [^(]*\([^()]*),\n\trowid(?=\n\))", RegexOptions.Compiled );

    public static async Task<string> DumpAsync( NpgsqlDataSource dataSource, CancellationToken cancellationToken )
    {
        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
        var statements = new List<string>();

        statements.AddRange( await QueryAsync( "SHOW CREATE ALL SCHEMAS" ).ConfigureAwait( false ) );
        statements.AddRange( await QueryAsync(
            "SELECT 'COMMENT ON SCHEMA ' || quote_ident(nspname) || ' IS ' || quote_literal(obj_description(oid, 'pg_namespace')) " +
            $"FROM pg_namespace WHERE nspname {UserSchemas} AND obj_description(oid, 'pg_namespace') IS NOT NULL ORDER BY nspname" ).ConfigureAwait( false ) );
        statements.AddRange( await QueryAsync( "SHOW CREATE ALL TYPES" ).ConfigureAwait( false ) );

        // An identity column creates its sequence by itself.
        const string columns =
            "SELECT CASE WHEN table_type = 'BASE TABLE' THEN pg_get_serial_sequence(quote_ident(table_schema) || '.' || quote_ident(table_name), column_name) END AS sequence, " +
            "quote_ident(table_schema) || '.' || quote_ident(table_name) || '.' || quote_ident(column_name) AS owner, is_identity " +
            $"FROM information_schema.columns JOIN information_schema.tables USING (table_catalog, table_schema, table_name) WHERE table_schema {UserSchemas}";
        var identities = await QueryAsync( $"SELECT 'CREATE SEQUENCE ' || sequence || ' ' FROM ({columns}) c WHERE sequence IS NOT NULL AND is_identity = 'YES'" ).ConfigureAwait( false );

        statements.AddRange( (await QueryAsync( "SHOW CREATE ALL TABLES" ).ConfigureAwait( false ))
            .Where( statement => !identities.Any( identity => statement.StartsWith( identity, StringComparison.Ordinal ) ) )
            .SelectMany( SplitIndexes ) );

        // SHOW CREATE ALL TABLES leaves the rest of this out.
        statements.AddRange( await QueryAsync(
            $"SELECT 'ALTER SEQUENCE ' || sequence || ' OWNED BY ' || owner FROM ({columns}) c WHERE sequence IS NOT NULL AND is_identity = 'NO' ORDER BY 1" ).ConfigureAwait( false ) );
        statements.AddRange( await QueryAsync(
            "SELECT i.indexdef FROM pg_indexes i JOIN pg_matviews v ON v.schemaname = i.schemaname AND v.matviewname = i.tablename " +
            $"WHERE i.schemaname {UserSchemas} AND i.indexname <> i.tablename || '_pkey' ORDER BY i.schemaname, i.tablename, i.indexname" ).ConfigureAwait( false ) );

        // SHOW CREATE ALL ROUTINES has a random order. In the order of creation, a routine comes
        // after those it calls.
        statements.AddRange( await QueryAsync(
            "SELECT pg_get_functiondef(p.oid) FROM pg_proc p JOIN pg_namespace n ON n.oid = p.pronamespace " +
            $"WHERE n.nspname {UserSchemas} ORDER BY p.oid" ).ConfigureAwait( false ) );

        foreach ( var table in await QueryAsync(
            "SELECT quote_ident(table_schema) || '.' || quote_ident(table_name) FROM information_schema.tables " +
            $"WHERE table_type = 'BASE TABLE' AND table_schema {UserSchemas} ORDER BY 1" ).ConfigureAwait( false ) )
        {
            statements.AddRange( Settings( (await QueryAsync( $"SELECT create_statement FROM [SHOW CREATE TABLE {table}]" ).ConfigureAwait( false )).Single() ) );
        }

        statements.AddRange( await QueryAsync( "SHOW CREATE ALL TRIGGERS" ).ConfigureAwait( false ) );
        statements.AddRange( await QueryAsync(
            "SELECT 'ALTER TABLE ' || quote_ident(n.nspname) || '.' || quote_ident(c.relname) || ' DISABLE TRIGGER ' || quote_ident(t.tgname) " +
            "FROM pg_trigger t JOIN pg_class c ON c.oid = t.tgrelid JOIN pg_namespace n ON n.oid = c.relnamespace WHERE t.tgenabled = 'D' ORDER BY 1" ).ConfigureAwait( false ) );

        // The provisioner gives the database a name that nothing else can contain.
        var database = connection.Database;
        return string.Concat( statements.Select( statement =>
            HiddenKey.Replace( statement, "$1" ).Replace( $"{database}.", "" ).TrimEnd().TrimEnd( ';' ) + ";\n\n" ) );

        async Task<List<string>> QueryAsync( string sql )
        {
            await using var command = new NpgsqlCommand( sql, connection );
            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );

            var values = new List<string>();
            while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                values.Add( reader.GetString( 0 ) );

            return values;
        }
    }

    // CockroachDB prints an index inside its table. As a statement of its own, an index that a
    // migration adds to an earlier table can go into the squash.
    internal static IEnumerable<string> SplitIndexes( string statement )
    {
        var table = CreateTable.Match( statement );
        var end = statement.IndexOf( "\n)", StringComparison.Ordinal );

        if ( !table.Success || end < 0 )
            return [statement];

        var definitions = new List<string>();
        var indexes = new List<string>();

        foreach ( var line in statement[table.Length..end].Split( '\n' ) )
        {
            var definition = line.EndsWith( ',' ) ? line[..^1] : line;
            var index = Index.Match( definition );

            // A hash-sharded index needs its hidden column, which is in the table.
            if ( index.Success && !definition.Contains( " USING HASH" ) )
                indexes.Add( $"CREATE {index.Groups["kind"].Value} {index.Groups["name"].Value} ON {table.Groups["name"].Value} {index.Groups["rest"].Value}" );
            else
                definitions.Add( definition );
        }

        return [$"{table.Value}{string.Join( ",\n", definitions )}{statement[end..]}", .. indexes];
    }

    // Row-level security and zone settings, which only SHOW CREATE TABLE prints.
    private static IEnumerable<string> Settings( string createTable ) =>
        PostgresStatementSplitter.Split( createTable )
            .Where( statement => statement.StartsWith( "CREATE POLICY ", StringComparison.Ordinal )
                || (statement.StartsWith( "ALTER ", StringComparison.Ordinal )
                    && (statement.Contains( " ROW LEVEL SECURITY" ) || statement.Contains( " CONFIGURE ZONE " ))) );
}
