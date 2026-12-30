using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;


namespace Hyperbee.Migrations.Cassandra.Samples;

/// <summary>
/// The <see cref="IMigrationHost"/> the CLI discovers (per ADR-0024). It wires these
/// migrations to the connection string the caller supplies.
/// </summary>
public class CassandraMigrationsHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSingleton<ICluster>( _ => CassandraClusterFactory.Create( context.ConnectionString ) );
        services.AddSingleton( provider => provider.GetRequiredService<ICluster>().Connect() );
        services.AddCassandraMigrations( opts =>
        {
            opts.Assemblies = [typeof( CassandraMigrationsHost ).Assembly];
            context.OverrideOptions?.Invoke( opts );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
