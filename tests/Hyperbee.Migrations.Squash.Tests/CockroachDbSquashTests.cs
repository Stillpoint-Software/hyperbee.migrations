using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Providers.Postgres.Squash;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class CockroachDbSquashTests
{
    [TestMethod]
    [DataRow( "PostgreSQL 17.4 on x86_64-pc-linux-musl, compiled by gcc", "postgres", "" )]
    [DataRow( "CockroachDB CCL v26.4.3 (x86_64-pc-linux-gnu, built 2026/12/09 12:21:30, go1.26.11)", "cockroachdb", "v26.4.3" )]
    [DataRow( "PostgreSQL 15.12-YB-2025.2.9.1-b0 on x86_64-pc-linux-gnu, compiled by clang", "yugabytedb", "2025.2.9.1" )]
    public void The_server_version_names_the_engine( string version, string name, string number )
    {
        Assert.AreEqual( new PostgresEngine( name, number ), PostgresEngine.Parse( version ) );
    }

    [TestMethod]
    [DataRow( "cockroachdb", "v26.4.9", true )]
    [DataRow( "cockroachdb", "v26.3.3", false )]
    [DataRow( "postgres", "", false )]
    public void A_squash_is_for_one_engine_and_release( string engine, string version, bool compatible )
    {
        var squashed = new PostgresTopologySignature { Engine = "cockroachdb", EngineVersion = "v26.4.3" };

        Assert.AreEqual( compatible, squashed.IsCompatibleWith( squashed with { Engine = engine, EngineVersion = version }, out _ ) );
    }

    [TestMethod]
    public void Indexes_become_statements_after_their_table()
    {
        const string table = """
            CREATE TABLE app."Odd (Name" (
            	id INT8 NOT NULL,
            	name STRING NULL DEFAULT 'INDEX x (id)':::STRING,
            	CONSTRAINT pk PRIMARY KEY (id ASC),
            	UNIQUE INDEX "my idx" (name ASC) STORING (id) WHERE name != 'a, b; (':::STRING,
            	INVERTED INDEX words (name gin_trgm_ops),
            	INDEX hashed (name ASC) USING HASH WITH (bucket_count=4),
            	FAMILY "primary" (id, name)
            ) WITH (schema_locked = true)
            """;

        var statements = CockroachDbSchema.SplitIndexes( table.Replace( "\r\n", "\n" ) ).ToArray();

        Assert.HasCount( 3, statements );
        Assert.Contains( "INDEX hashed", statements[0] );
        Assert.Contains( "'INDEX x (id)'", statements[0] );
        Assert.EndsWith( "\n\tFAMILY \"primary\" (id, name)\n) WITH (schema_locked = true)", statements[0] );
        Assert.AreEqual( "CREATE UNIQUE INDEX \"my idx\" ON app.\"Odd (Name\" (name ASC) STORING (id) WHERE name != 'a, b; (':::STRING", statements[1] );
        Assert.AreEqual( "CREATE INVERTED INDEX words ON app.\"Odd (Name\" (name gin_trgm_ops)", statements[2] );
    }

    [TestMethod]
    public void An_escaped_quote_does_not_end_an_e_string()
    {
        CollectionAssert.AreEqual(
            new[] { @"COMMENT ON TABLE t IS e'it\'s; -- done'", @"SELECT 'c:\'", "SELECT 2" },
            PostgresStatementSplitter.Split( @"COMMENT ON TABLE t IS e'it\'s; -- done'; SELECT 'c:\'; SELECT 2;" ).ToArray() );
    }
}
