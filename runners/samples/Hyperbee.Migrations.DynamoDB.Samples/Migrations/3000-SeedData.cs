using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.DynamoDB.Samples.Migrations;

// Writing an item replaces the one with the same key, which makes a second run harmless.
[Migration( 3000 )]
[DataMigration]
public class SeedData( IAmazonDynamoDB client, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await AddUserAsync( "1", "Admin User", "admin@example.com", cancellationToken );
        await AddUserAsync( "2", "John Doe", "john@example.com", cancellationToken );

        await AddProductAsync( "hardware", "Widget", "29.99", cancellationToken );
        await AddProductAsync( "electronics", "Gadget", "49.99", cancellationToken );

        logger.LogInformation( "Seeded users and products" );
    }

    private Task AddUserAsync( string id, string name, string email, CancellationToken cancellationToken ) =>
        client.PutItemAsync( "sample_users", new Dictionary<string, AttributeValue>
        {
            ["id"] = new( id ),
            ["name"] = new( name ),
            ["email"] = new( email )
        }, cancellationToken );

    private Task AddProductAsync( string category, string name, string price, CancellationToken cancellationToken ) =>
        client.PutItemAsync( "sample_products", new Dictionary<string, AttributeValue>
        {
            ["category"] = new( category ),
            ["name"] = new( name ),
            ["price"] = new() { N = price }
        }, cancellationToken );
}
