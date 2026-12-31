using FluentAssertions;
using Hyperbee.Migrations.Providers.Cassandra.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class CassandraMigrationSourceScannerTests
{
    [TestMethod]
    [DataRow( "mapper.InsertAsync( user );", "InsertAsync" )]
    [DataRow( "users.Where( x => x.Id == 1 ).Delete().Execute();", "Delete" )]
    [DataRow( "var cql = \"insert into shop.users (id) VALUES (1)\";", "INSERT" )]
    [DataRow( "var cql = $\"DELETE name FROM {table} WHERE id = 1\";", "DELETE" )]
    [DataRow( "var cql = \"UPDATE shop.users SET a = 1\";", "UPDATE" )]
    [DataRow( "var cql = \"UPDATE shop.users USING TTL 5 SET a = 1\";", "UPDATE" )]
    [DataRow( "var cql = $\"UPDATE {table} SET a = 1\";", "UPDATE" )]
    [DataRow( "var cql = \"TRUNCATE shop.users\";", "TRUNCATE" )]
    public void A_write_needs_an_annotation( string body, string hit )
    {
        var verdict = Judge( "[Migration( 1 )]", body );

        verdict.RequiresAnnotation.Should().BeTrue();
        verdict.DataOpHits.Should().Equal( hit );
    }

    [TestMethod]
    [DataRow( "session.ExecuteAsync( new SimpleStatement( \"CREATE TABLE shop.users (id int PRIMARY KEY)\" ) );" )]
    [DataRow( "session.ExecuteAsync( new SimpleStatement( \"ALTER TABLE shop.users ADD update_time int\" ) );" )]
    [DataRow( "session.ExecuteAsync( new SimpleStatement( \"SELECT * FROM shop.users\" ) );" )]
    [DataRow( "runner.AllCqlFromAsync();" )]
    [DataRow( "var x = 1; // INSERT INTO shop.users" )]
    public void A_table_change_or_a_read_does_not( string body ) =>
        Judge( "[Migration( 1 )]", body ).RequiresAnnotation.Should().BeFalse();

    [TestMethod]
    [DataRow( "DateTimeOffset.UtcNow" )]
    [DataRow( "System.Guid.NewGuid()" )]
    [DataRow( "new Random()" )]
    public void A_value_that_changes_on_every_run_needs_an_annotation( string expression ) =>
        Judge( "[Migration( 1 )]", $"var x = {expression};" ).NonDeterminismHits.Should().ContainSingle();

    [TestMethod]
    [DataRow( "[Migration( 1 )] [DataMigration]" )]
    [DataRow( "[Migration( 1 ), Hyperbee.Migrations.StructuralOnlyAttribute]" )]
    [DataRow( "" )]
    public void An_annotated_class_or_a_class_that_is_no_migration_passes( string attributes )
    {
        var verdict = Judge( attributes, "mapper.Insert( user );" );

        verdict.RequiresAnnotation.Should().BeFalse();
        verdict.DataOpHits.Should().ContainSingle();
    }

    private static MigrationSourceVerdict Judge( string attributes, string body ) =>
        CassandraMigrationSourceScanner.ScanSource( $"{attributes} public class M : Migration {{ void Up() {{ {body} }} }}", "M.cs" ).Single();
}
