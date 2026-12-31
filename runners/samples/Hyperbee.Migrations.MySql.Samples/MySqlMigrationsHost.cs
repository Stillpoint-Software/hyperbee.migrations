using Hyperbee.Migrations.Providers.MySql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace Hyperbee.Migrations.MySql.Samples;

/// <summary>
/// The <see cref="IMigrationHost"/> the CLI discovers (per ADR-0024). It wires these
/// migrations to the connection string the caller supplies.
/// </summary>
public class MySqlMigrationsHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSingleton( _ => new MySqlDataSource( context.ConnectionString ) );
        services.AddMySqlMigrations( opts =>
        {
            opts.Assemblies = [typeof( MySqlMigrationsHost ).Assembly];
            context.OverrideOptions?.Invoke( opts );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
