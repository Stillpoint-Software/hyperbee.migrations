using System.Text.Json.Nodes;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using FluentAssertions;
using Hyperbee.Migrations.Providers.DynamoDB.Parsers;
using Hyperbee.Migrations.Providers.DynamoDB.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class DynamoDBSquashScriptTests
{
    [TestMethod]
    public void Tables_that_stay_the_same_are_left_alone() =>
        Script( Table(), Table() ).Should().BeEmpty();

    [TestMethod]
    public void A_protected_table_is_unprotected_before_it_is_dropped()
    {
        var script = DynamoDBSquashScript.Difference( Tables( Table( """ "DeletionProtectionEnabled": true """ ) ), Tables( null ) );

        Statements( script ).Should().Equal( DynamoDBStatementType.UpdateTable, DynamoDBStatementType.DropTable );
    }

    [TestMethod]
    public void Each_index_change_is_its_own_statement()
    {
        var script = Script(
            Table( Indexes( Index( "a", "id" ), Index( "b", "id" ) ) ),
            Table( Indexes( Index( "c", "id" ), Index( "d", "id" ) ) ) );

        Statements( script ).Should().HaveCount( 4 );
        script.Should().Contain( "\"Delete\"" ).And.Contain( "\"Create\"" );
        script.LastIndexOf( "\"Delete\"", StringComparison.Ordinal ).Should().BeLessThan( script.IndexOf( "\"Create\"", StringComparison.Ordinal ) );
    }

    [TestMethod]
    public void An_index_whose_keys_change_is_replaced()
    {
        var script = Script( Table( Indexes( Index( "a", "id" ) ) ), Table( Indexes( Index( "a", "other" ) ) ) );

        Statements( script ).Should().HaveCount( 2 );
    }

    [TestMethod]
    public void A_removed_on_demand_limit_is_written_as_no_limit()
    {
        var script = Script( Table( """ "OnDemandThroughput": { "MaxReadRequestUnits": 10 } """ ), Table() );

        script.Should().Contain( "\"MaxReadRequestUnits\": -1" ).And.Contain( "\"MaxWriteRequestUnits\": -1" );
    }

    [TestMethod]
    public void Time_to_live_is_set_and_removed_but_never_moved()
    {
        Script( Table(), Table(), null, "a" ).Should().Contain( "\"Enabled\": true" );
        Script( Table(), Table(), "a", null ).Should().Contain( "\"Enabled\": false" );

        var move = () => Script( Table(), Table(), "a", "b" );
        move.Should().Throw<MigrationException>().WithMessage( "*the time to live attribute*" );
    }

    [TestMethod]
    [DataRow( """ "KeySchema": [{ "AttributeName": "other", "KeyType": "HASH" }] """ )]
    [DataRow( """ "AttributeDefinitions": [{ "AttributeName": "id", "AttributeType": "N" }] """ )]
    [DataRow( """ "LocalSecondaryIndexes": [{ "IndexName": "l", "KeySchema": [] }] """ )]
    [DataRow( """ "Tags": [{ "Key": "k", "Value": "v" }] """ )]
    [DataRow( """ "ResourcePolicy": "{}" """ )]
    public void A_change_that_cannot_be_made_in_place_is_refused( string change )
    {
        var act = () => Script( Table(), Table( change ) );

        act.Should().Throw<MigrationException>().WithMessage( "*of the table `users`*" );
    }

    // ---- settings that DynamoDB Local forgets --------------------------------

    [TestMethod]
    public void The_last_request_decides_a_forgotten_setting()
    {
        Forgotten(
            new CreateTableRequest { TableName = "users", TableClass = TableClass.STANDARD_INFREQUENT_ACCESS, Tags = [new Tag { Key = "b" }, new Tag { Key = "a" }] },
            new UpdateTableRequest { TableName = "arn:aws:dynamodb:us-east-1:000000000000:table/users", TableClass = TableClass.STANDARD } )
            .ToJsonString().Should().Be( """{"Tags":[{"Key":"a"},{"Key":"b"}]}""" );
    }

    [TestMethod]
    public void A_dropped_table_loses_its_settings() =>
        Forgotten(
            new CreateTableRequest { TableName = "users", TableClass = TableClass.STANDARD_INFREQUENT_ACCESS },
            new DeleteTableRequest { TableName = "users" },
            new CreateTableRequest { TableName = "users" } )
            .Count.Should().Be( 0 );

    [TestMethod]
    public void A_setting_that_nothing_reports_is_refused()
    {
        var act = () => Forgotten( new UpdateTableRequest { TableName = "users", ReplicaUpdates = [new ReplicationGroupUpdate()] } );

        act.Should().Throw<MigrationException>().WithMessage( "*sets ReplicaUpdates on the table `users`*" );
    }

    private static JsonObject Forgotten( params AmazonDynamoDBRequest[] requests ) =>
        DynamoDBSnapshot.ForgottenSettings( requests, "ledger" )["users"];

    // ---- helpers -------------------------------------------------------------

    private static string Script( JsonObject before, JsonObject after, string ttlBefore = null, string ttlAfter = null ) =>
        DynamoDBSquashScript.Difference( Tables( before, ttlBefore ), Tables( after, ttlAfter ) );

    private static Dictionary<string, DynamoDBTableSnapshot> Tables( JsonObject table, string ttl = null ) =>
        table == null ? [] : new() { ["users"] = new DynamoDBTableSnapshot( table, ttl, 0 ) };

    private static DynamoDBStatementType[] Statements( string script ) =>
        DynamoDBStatementParser.ParseScript( script ).Select( statement => statement.Type ).ToArray();

    private static JsonObject Table( string change = null )
    {
        var table = JsonNode.Parse( """
            {
              "AttributeDefinitions": [{ "AttributeName": "id", "AttributeType": "S" }, { "AttributeName": "other", "AttributeType": "S" }],
              "KeySchema": [{ "AttributeName": "id", "KeyType": "HASH" }],
              "BillingMode": "PAY_PER_REQUEST"
            }
            """ )!.AsObject();

        foreach ( var (name, value) in JsonNode.Parse( $"{{{change}}}" )!.AsObject() )
            table[name] = value!.DeepClone();

        return table;
    }

    private static string Indexes( params string[] indexes ) => $"\"GlobalSecondaryIndexes\": [{string.Join( ",", indexes )}]";

    private static string Index( string name, string key ) =>
        $$"""{ "IndexName": "{{name}}", "KeySchema": [{ "AttributeName": "{{key}}", "KeyType": "HASH" }], "Projection": { "ProjectionType": "ALL" } }""";
}
