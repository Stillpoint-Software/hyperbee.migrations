using Hyperbee.Migrations.Providers.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.SqlServer.Samples;

/// <summary>
/// The <see cref="IMigrationHost"/> the CLI discovers (per ADR-0024). It wires these
/// migrations to the connection string the caller supplies.
/// </summary>
public class SqlServerMigrationsHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSqlServerConnection( context.ConnectionString );
        services.AddSqlServerMigrations( opts =>
        {
            opts.Assemblies = [typeof( SqlServerMigrationsHost ).Assembly];
            context.OverrideOptions?.Invoke( opts );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
