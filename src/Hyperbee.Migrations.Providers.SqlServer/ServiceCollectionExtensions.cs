using System.Reflection;
using System.Runtime.Loader;
using Hyperbee.Migrations.Providers.SqlServer.Resources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.SqlServer;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="SqlServerConnectionFactory"/> that the migration runner opens
    /// its connections from. To configure each connection, register your own subclass instead.
    /// </summary>
    public static IServiceCollection AddSqlServerConnection( this IServiceCollection services, string connectionString )
    {
        ArgumentNullException.ThrowIfNull( services );

        services.TryAddSingleton( new SqlServerConnectionFactory( connectionString ) );
        return services;
    }

    public static IServiceCollection AddSqlServerMigrations( this IServiceCollection services )
    {
        return AddSqlServerMigrations( services, null, Assembly.GetCallingAssembly() );
    }

    public static IServiceCollection AddSqlServerMigrations( this IServiceCollection services, Action<SqlServerMigrationOptions> configuration )
    {
        return AddSqlServerMigrations( services, configuration, Assembly.GetCallingAssembly() );
    }

    private static IServiceCollection AddSqlServerMigrations( IServiceCollection services, Action<SqlServerMigrationOptions> configuration, Assembly defaultAssembly )
    {
        SqlServerMigrationOptions OptionsFactory( IServiceProvider provider )
        {
            var options = new SqlServerMigrationOptions( new DefaultMigrationActivator( provider ) );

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
        services.TryAddSingleton( provider => new SqlServerRecordStore(
            provider.GetRequiredService<SqlServerConnectionFactory>(),
            provider.GetRequiredService<SqlServerMigrationOptions>(),
            provider.GetRequiredService<ILogger<SqlServerRecordStore>>() ) );
        services.TryAddSingleton( provider => new SqlServerMigrationRunner(
            provider.GetRequiredService<SqlServerRecordStore>(),
            provider.GetRequiredService<SqlServerMigrationOptions>(),
            provider.GetRequiredService<ILoggerFactory>() ) );

        // Base-type aliases (per ADR-0023 amendment F1): this provider's when it is the only
        // one, and factories that throw and name the providers when there are several.
        services.RegisterBaseAliases(
            "SqlServer",
            provider => provider.GetRequiredService<SqlServerMigrationOptions>(),
            provider => provider.GetRequiredService<SqlServerRecordStore>(),
            provider => provider.GetRequiredService<SqlServerMigrationRunner>() );

        services.AddTransient( typeof( SqlServerResourceRunner<> ) );

        return services;
    }

    private static IEnumerable<T> GetEnumerable<T>( this IConfiguration config, string key )
        => config.GetSection( key ).Get<IEnumerable<T>>() ?? [];
}
