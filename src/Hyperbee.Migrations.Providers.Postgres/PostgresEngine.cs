using System.Text.RegularExpressions;

namespace Hyperbee.Migrations.Providers.Postgres;

// PostgreSQL, or a database that speaks its protocol. They differ in how they handle DDL and in
// how they print their schema.
internal sealed record PostgresEngine( string Name, string Version )
{
    public const string Postgres = "postgres";
    public const string CockroachDb = "cockroachdb";
    public const string YugabyteDb = "yugabytedb";

    private static readonly Regex Cockroach = new( @"\bCockroachDB\b.*?\b(v\d[\w.+-]*)", RegexOptions.Compiled );
    private static readonly Regex Yugabyte = new( @"-YB-(\d+(\.\d+)*)", RegexOptions.Compiled );

    /// <summary>Reads the answer to <c>SELECT version()</c>.</summary>
    public static PostgresEngine Parse( string version )
    {
        if ( Cockroach.Match( version ) is { Success: true } cockroach )
            return new PostgresEngine( CockroachDb, cockroach.Groups[1].Value );

        return Yugabyte.Match( version ) is { Success: true } yugabyte
            ? new PostgresEngine( YugabyteDb, yugabyte.Groups[1].Value )
            : new PostgresEngine( Postgres, "" );
    }

    /// <summary>The part of a version that changes when features do, such as <c>v26.4</c>.</summary>
    public static string Series( string version ) => string.Join( ".", version.Split( '.' ).Take( 2 ) );
}
