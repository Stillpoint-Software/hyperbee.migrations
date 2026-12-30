using FluentAssertions;
using Hyperbee.Migrations.Providers.DynamoDB.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class DynamoDBMigrationSourceScannerTests
{
    [TestMethod]
    [DataRow( "client.PutItemAsync( table, item );", "PutItemAsync" )]
    [DataRow( "client.BatchWriteItemAsync( request );", "BatchWriteItemAsync" )]
    [DataRow( "client.TransactWriteItemsAsync( request );", "TransactWriteItemsAsync" )]
    [DataRow( "client.ExecuteStatementAsync( request );", "ExecuteStatementAsync" )]
    [DataRow( "context.SaveAsync( user );", "SaveAsync" )]
    [DataRow( "runner.DocumentsFromAsync( folders );", "DocumentsFromAsync" )]
    [DataRow( "var sql = \"insert into \\\"users\\\" value {}\";", "INSERT" )]
    [DataRow( "var sql = $\"DELETE FROM {table} WHERE id = '1'\";", "DELETE" )]
    [DataRow( "var sql = \"UPDATE \\\"users\\\" SET a = 1\";", "UPDATE" )]
    public void A_write_needs_an_annotation( string body, string hit )
    {
        var verdict = Judge( "[Migration( 1 )]", body );

        verdict.RequiresAnnotation.Should().BeTrue();
        verdict.DataOpHits.Should().Equal( hit );
    }

    [TestMethod]
    [DataRow( "client.CreateTableAsync( request );" )]
    [DataRow( "client.UpdateTableAsync( request );" )]
    [DataRow( "client.DeleteTableAsync( name );" )]
    [DataRow( "client.GetItemAsync( request );" )]
    [DataRow( "runner.StatementsFromAsync( name );" )]
    [DataRow( "var sql = \"UPDATE TABLE users {}\"; // client.PutItemAsync()" )]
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
        var verdict = Judge( attributes, "client.PutItemAsync( table, item );" );

        verdict.RequiresAnnotation.Should().BeFalse();
        verdict.DataOpHits.Should().ContainSingle();
    }

    private static MigrationSourceVerdict Judge( string attributes, string body ) =>
        DynamoDBMigrationSourceScanner.ScanSource( $"{attributes} public class M : Migration {{ void Up() {{ {body} }} }}", "M.cs" ).Single();
}
