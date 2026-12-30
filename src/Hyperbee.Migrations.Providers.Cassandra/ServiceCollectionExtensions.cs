using System.Reflection;
using System.Runtime.Loader;
using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Resources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Cassandra;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddCassandraMigrations( this IServiceCollection services )
    {
        return AddCassandraMigrations( services, null, Assembly.GetCallingAssembly() );
    }

    public static IServiceCollection AddCassandraMigrations( this IServiceCollection services, Action<CassandraMigrationOptions> configuration )
    {
        return AddCassandraMigrations( services, configuration, Assembly.GetCallingAssembly() );
    }

    private static IServiceCollection AddCassandraMigrations( IServiceCollection services, Action<CassandraMigrationOptions> configuration, Assembly defaultAssembly )
    {
        CassandraMigrationOptions OptionsFactory( IServiceProvider provider )
        {
            var options = new CassandraMigrationOptions( new DefaultMigrationActivator( provider ) );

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
        services.TryAddSingleton( provider => new CassandraRecordStore(
            provider.GetRequiredService<ISession>(),
            provider.GetRequiredService<CassandraMigrationOptions>(),
            provider.GetRequiredService<ILogger<CassandraRecordStore>>() ) );
        services.TryAddSingleton( provider => new CassandraMigrationRunner(
            provider.GetRequiredService<CassandraRecordStore>(),
            provider.GetRequiredService<CassandraMigrationOptions>(),
            provider.GetRequiredService<ILoggerFactory>() ) );

        // Base-type aliases (per ADR-0023 amendment F1): this provider's when it is the only
        // one, and factories that throw and name the providers when there are several.
        services.RegisterBaseAliases(
            "Cassandra",
            provider => provider.GetRequiredService<CassandraMigrationOptions>(),
            provider => provider.GetRequiredService<CassandraRecordStore>(),
            provider => provider.GetRequiredService<CassandraMigrationRunner>() );

        services.AddTransient( typeof( CassandraResourceRunner<> ) );

        return services;
    }

    private static IEnumerable<T> GetEnumerable<T>( this IConfiguration config, string key )
        => config.GetSection( key ).Get<IEnumerable<T>>() ?? [];
}
