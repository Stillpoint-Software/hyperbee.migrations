using System.Reflection;
using System.Runtime.Loader;
using Amazon.DynamoDBv2;
using Hyperbee.Migrations.Providers.DynamoDB.Resources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.DynamoDB;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddDynamoDBMigrations( this IServiceCollection services )
    {
        return AddDynamoDBMigrations( services, null, Assembly.GetCallingAssembly() );
    }

    public static IServiceCollection AddDynamoDBMigrations( this IServiceCollection services, Action<DynamoDBMigrationOptions> configuration )
    {
        return AddDynamoDBMigrations( services, configuration, Assembly.GetCallingAssembly() );
    }

    private static IServiceCollection AddDynamoDBMigrations( IServiceCollection services, Action<DynamoDBMigrationOptions> configuration, Assembly defaultAssembly )
    {
        DynamoDBMigrationOptions OptionsFactory( IServiceProvider provider )
        {
            var options = new DynamoDBMigrationOptions( new DefaultMigrationActivator( provider ) );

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
        services.TryAddSingleton( provider => new DynamoDBRecordStore(
            provider.GetRequiredService<IAmazonDynamoDB>(),
            provider.GetRequiredService<DynamoDBMigrationOptions>(),
            provider.GetRequiredService<ILogger<DynamoDBRecordStore>>() ) );
        services.TryAddSingleton( provider => new DynamoDBMigrationRunner(
            provider.GetRequiredService<DynamoDBRecordStore>(),
            provider.GetRequiredService<DynamoDBMigrationOptions>(),
            provider.GetRequiredService<ILoggerFactory>() ) );

        // Base-type aliases (per ADR-0023 amendment F1): this provider's when it is the only
        // one, and factories that throw and name the providers when there are several.
        services.RegisterBaseAliases(
            "DynamoDB",
            provider => provider.GetRequiredService<DynamoDBMigrationOptions>(),
            provider => provider.GetRequiredService<DynamoDBRecordStore>(),
            provider => provider.GetRequiredService<DynamoDBMigrationRunner>() );

        services.AddTransient( typeof( DynamoDBResourceRunner<> ) );

        return services;
    }

    private static IEnumerable<T> GetEnumerable<T>( this IConfiguration config, string key )
        => config.GetSection( key ).Get<IEnumerable<T>>() ?? [];
}
