using Hyperbee.Migrations.Squash;
using Testcontainers.DynamoDb;

namespace Hyperbee.Migrations.Providers.DynamoDB.Squash;

/// <summary>Starts an empty DynamoDB Local container.</summary>
public sealed class DynamoDBEphemeralProvisioner : IEphemeralProvisioner
{
    public const string DefaultImage = "amazon/dynamodb-local:3.3.2";

    public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken )
    {
        var image = hints != null && hints.TryGetValue( "image", out var hint ) && !string.IsNullOrWhiteSpace( hint ) ? hint : DefaultImage;
        var container = new DynamoDbBuilder( image )
            .WithCleanUp( true )
            // One database for every client. Without it, a project that uses its own region or key
            // would build its tables where the squash does not look.
            .WithCommand( "-jar", "DynamoDBLocal.jar", "-inMemory", "-sharedDb" )
            .Build();

        try
        {
            await container.StartAsync( cancellationToken ).ConfigureAwait( false );
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait( false );
            throw;
        }

        return new Fixture( container );
    }

    private sealed class Fixture( DynamoDbContainer container ) : IEphemeralFixture
    {
        // The credentials only have to be present.
        public string ConnectionString { get; } = $"ServiceUrl={container.GetConnectionString()};AccessKey=local;SecretKey=local";

        public IReadOnlyDictionary<string, string> Metadata { get; } = new Dictionary<string, string>();

        public ValueTask DisposeAsync() => container.DisposeAsync();
    }
}
