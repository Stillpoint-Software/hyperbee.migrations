using System.Reflection;
using System.Runtime.Loader;
using Hyperbee.Migrations.Providers.MySql.Resources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Hyperbee.Migrations.Providers.MySql;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddMySqlMigrations( this IServiceCollection services )
    {
        return AddMySqlMigrations( services, null, Assembly.GetCallingAssembly() );
    }

    public static IServiceCollection AddMySqlMigrations( this IServiceCollection services, Action<MySqlMigrationOptions> configuration )
    {
        return AddMySqlMigrations( services, configuration, Assembly.GetCallingAssembly() );
    }

    private static IServiceCollection AddMySqlMigrations( IServiceCollection services, Action<MySqlMigrationOptions> configuration, Assembly defaultAssembly )
    {
        MySqlMigrationOptions OptionsFactory( IServiceProvider provider )
        {
            var options = new MySqlMigrationOptions( new DefaultMigrationActivator( provider ) );

            configuration?.Invoke( options );

            // concat any options.Assemblies with IConfiguration `FromAssemblies` and `FromPaths`

            var config = provider.GetRequiredService<IConfiguration>();

            var nameAssemblies = config
                .GetEnumerable<string>( "Migrations:FromAssemblies" )
                .Select( name => Assembly.Load( new AssemblyName( name ) ) );

            var pathAssemblies = config
                .GetEnumerable<string>( "Migrations:FromPaths" )
                .Select( name => AssemblyLoadContext.Default.LoadFromAssemblyPath( Path.GetFullPath( name ) ) );

            options.Assemblies = options.Assemblies
                .Concat( nameAssemblies )
                .Concat( pathAssemblies )
                .Distinct()
                .DefaultIfEmpty( defaultAssembly )
                .ToList();

            return options;
        }

        // Concrete provider-typed registrations (per ADR-0023). TryAddSingleton makes a
        // duplicate call harmless, and the factory delegate keeps the record store internal.
        services.TryAddSingleton( OptionsFactory );
        services.TryAddSingleton( provider => new MySqlRecordStore(
            provider.GetRequiredService<MySqlDataSource>(),
            provider.GetRequiredService<MySqlMigrationOptions>(),
            provider.GetRequiredService<ILogger<MySqlRecordStore>>() ) );
        services.TryAddSingleton( provider => new MySqlMigrationRunner(
            provider.GetRequiredService<MySqlRecordStore>(),
            provider.GetRequiredService<MySqlMigrationOptions>(),
            provider.GetRequiredService<ILoggerFactory>() ) );

        // Base-type aliases (per ADR-0023 amendment F1): this provider's when it is the only
        // one, and factories that throw and name the providers when there are several.
        services.RegisterBaseAliases(
            "MySql",
            provider => provider.GetRequiredService<MySqlMigrationOptions>(),
            provider => provider.GetRequiredService<MySqlRecordStore>(),
            provider => provider.GetRequiredService<MySqlMigrationRunner>() );

        services.AddTransient( typeof( MySqlResourceRunner<> ) );

        return services;
    }

    private static IEnumerable<T> GetEnumerable<T>( this IConfiguration config, string key )
        => config.GetSection( key ).Get<IEnumerable<T>>() ?? [];
}
