using Amazon.DynamoDBv2;
using Hyperbee.Migrations.Providers.DynamoDB;

namespace Hyperbee.Migrations.Integration.Tests.DynamoDB;

#if INTEGRATIONS

// One DynamoDB Local container. It keeps a separate database for each access key, so every
// test gets an empty one.
public static class DynamoDBTestDatabase
{
    private static readonly Lazy<Task<string>> ServiceUrl = new( async () =>
    {
        var container = new Testcontainers.DynamoDb.DynamoDbBuilder( "amazon/dynamodb-local:3.3.2" ).WithCleanUp( true ).Build();
        await container.StartAsync();
        return container.GetConnectionString();
    } );

    public static async Task<string> CreateAsync() =>
        $"ServiceUrl={await ServiceUrl.Value};AccessKey={Guid.NewGuid():N};SecretKey=local";

    public static async Task<IAmazonDynamoDB> CreateClientAsync() => DynamoDBClientFactory.Create( await CreateAsync() );
}

#endif
