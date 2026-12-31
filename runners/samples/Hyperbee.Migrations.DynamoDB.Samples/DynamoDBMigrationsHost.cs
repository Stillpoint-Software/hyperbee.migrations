using Amazon.DynamoDBv2;
using Hyperbee.Migrations.Providers.DynamoDB;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;


namespace Hyperbee.Migrations.DynamoDB.Samples;

/// <summary>
/// The <see cref="IMigrationHost"/> the CLI discovers (per ADR-0024). It wires these
/// migrations to the connection string the caller supplies.
/// </summary>
public class DynamoDBMigrationsHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSingleton<IAmazonDynamoDB>( _ => DynamoDBClientFactory.Create( context.ConnectionString ) );
        services.AddDynamoDBMigrations( opts =>
        {
            opts.Assemblies = [typeof( DynamoDBMigrationsHost ).Assembly];
            context.OverrideOptions?.Invoke( opts );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
