using FluentAssertions;
using Hyperbee.Migrations.Providers.MySql.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class MySqlSquashTests
{
    [TestMethod]
    [DataRow( "INSERT INTO t (id) VALUES (1)", "INSERT" )]
    [DataRow( "insert ignore t values (1)", "INSERT" )]
    [DataRow( "REPLACE t (id) SELECT id FROM u", "REPLACE" )]
    [DataRow( "UPDATE t JOIN u ON t.id = u.id SET t.a = 1", "UPDATE" )]
    [DataRow( "DELETE FROM t WHERE id = 1", "DELETE" )]
    [DataRow( "DELETE t FROM t JOIN u ON t.id = u.id", "DELETE" )]
    [DataRow( "TRUNCATE t", "TRUNCATE" )]
    [DataRow( "LOAD DATA LOCAL INFILE 'x' INTO TABLE t", "LOAD" )]
    [DataRow( "CREATE TABLE copy AS SELECT * FROM t", "CREATE" )]
    [DataRow( "CREATE TABLE t (id int, FOREIGN KEY (id) REFERENCES u (id) ON DELETE CASCADE ON UPDATE SET NULL)", null )]
    [DataRow( "ALTER TABLE t ADD at timestamp DEFAULT CURRENT_TIMESTAMP ON UPDATE CURRENT_TIMESTAMP", null )]
    [DataRow( "CREATE TRIGGER tr AFTER INSERT ON t FOR EACH ROW INSERT INTO log (id) VALUES (NEW.id)", null )]
    [DataRow( "CREATE DEFINER=`a`@`%` PROCEDURE p() DELETE FROM t", null )]
    [DataRow( "GRANT INSERT, UPDATE, DELETE ON app.* TO app", null )]
    [DataRow( "SELECT REPLACE(name, 'a', 'b') FROM t FOR UPDATE", null )]
    public void Statements_that_write_rows_are_recognized( string sql, string verb ) =>
        MySqlMigrationSourceScanner.Verb( sql ).Should().Be( verb );

    [TestMethod]
    [DataRow( "Run( $\"UPDATE {table} SET a = 1\" );", "UPDATE" )]
    [DataRow( "await bulkCopy.WriteToServerAsync( reader );", "MySqlBulkCopy" )]
    [DataRow( "await new MySqlBulkLoader( connection ).LoadAsync();", "MySqlBulkLoader" )]
    public void A_migration_that_writes_rows_needs_an_annotation( string statement, string hit )
    {
        Scan( "", statement ).Should().BeEquivalentTo( new { RequiresAnnotation = true, DataOpHits = new[] { hit } } );
        Scan( "[DataMigration]", statement ).RequiresAnnotation.Should().BeFalse();
        Scan( "[StructuralOnly]", statement ).RequiresAnnotation.Should().BeFalse();
    }

    [TestMethod]
    public void A_migration_that_differs_on_every_run_needs_an_annotation()
    {
        Scan( "", "Run( DateTime.UtcNow );" ).RequiresAnnotation.Should().BeTrue();
        Scan( "", "Run( \"CREATE TABLE t (id int)\" );" ).RequiresAnnotation.Should().BeFalse();
    }

    [TestMethod]
    public void A_squash_fits_the_same_or_a_newer_server()
    {
        var signature = Signature( "mysql", "8.4", "utf8mb4_bin" );

        signature.IsCompatibleWith( Signature( "mysql", "9.1", "utf8mb4_bin" ), out _ ).Should().BeTrue();

        foreach ( var other in new[] { Signature( "mysql", "8.0", "utf8mb4_bin" ), Signature( "mariadb", "11.8", "utf8mb4_bin" ), Signature( "mysql", "8.4", "latin1_bin" ) } )
        {
            signature.IsCompatibleWith( other, out var reason ).Should().BeFalse();
            reason.Should().NotBeNullOrEmpty();
        }

        static MySqlTopologySignature Signature( string engine, string version, string collation ) => new( engine, Version.Parse( version ), collation );
    }

    private static MigrationSourceVerdict Scan( string attribute, string statement ) =>
        MySqlMigrationSourceScanner.ScanSource(
            $$"""
            [Migration( 1000 )] {{attribute}}
            public class M : Migration
            {
                public override async Task UpAsync( CancellationToken cancellationToken = default )
                {
                    {{statement}}
                }
            }
            """, "M.cs" ).Single();
}
