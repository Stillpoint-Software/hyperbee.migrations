using Hyperbee.Migrations.Providers.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Sqlite.Samples;

/// <summary>
/// IMigrationHost implementation discovered by the CLI (per ADR-0024). Wires
/// the sample project's AddSqliteMigrations setup with the caller-supplied
/// connection string. The CLI's squash + recover verbs discover this type by
/// walking the migration assembly's reference closure.
/// </summary>
public class SqliteMigrationsHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSqliteConnection( context.ConnectionString );

        services.AddSqliteMigrations( opts =>
        {
            opts.Assemblies = new[] { typeof( SqliteMigrationsHost ).Assembly };
            context.OverrideOptions?.Invoke( opts );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
