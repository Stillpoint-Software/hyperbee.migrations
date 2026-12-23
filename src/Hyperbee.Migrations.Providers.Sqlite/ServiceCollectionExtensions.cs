using System.Reflection;
using System.Runtime.Loader;
using Hyperbee.Migrations.Providers.Sqlite.Resources;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Sqlite;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the <see cref="SqliteConnectionFactory"/> the migration runner opens
    /// its connections from. <c>Microsoft.Data.Sqlite</c> ships no data-source type and
    /// no DI extension of its own, so unlike the other providers there is no
    /// consumer-registered client to pick up; register one here, or register your own
    /// <see cref="SqliteConnectionFactory"/> subclass to control pragmas per connection.
    /// </summary>
    public static IServiceCollection AddSqliteConnection( this IServiceCollection services, string connectionString )
    {
        ArgumentNullException.ThrowIfNull( services );
        ArgumentException.ThrowIfNullOrWhiteSpace( connectionString );

        services.TryAddSingleton( new SqliteConnectionFactory( connectionString ) );
        return services;
    }

    public static IServiceCollection AddSqliteMigrations( this IServiceCollection services )
    {
        return AddSqliteMigrations( services, null, Assembly.GetCallingAssembly() );
    }

    public static IServiceCollection AddSqliteMigrations( this IServiceCollection services, Action<SqliteMigrationOptions> configuration )
    {
        return AddSqliteMigrations( services, configuration, Assembly.GetCallingAssembly() );
    }

    private static IServiceCollection AddSqliteMigrations( IServiceCollection services, Action<SqliteMigrationOptions> configuration, Assembly defaultAssembly )
    {
        SqliteMigrationOptions SqliteMigrationOptionsFactory( IServiceProvider provider )
        {
            var options = new SqliteMigrationOptions( new DefaultMigrationActivator( provider ) );

            // invoke the configuration

            configuration?.Invoke( options );

            // concat any options.Assemblies with IConfiguration `FromAssemblies` and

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

        // Concrete provider-typed registrations (per ADR-0023). Stored via
        // TryAddSingleton + factory delegate so duplicate AddSqliteMigrations
        // calls are idempotent and the internal record-store type stays
        // internal.
        services.TryAddSingleton( SqliteMigrationOptionsFactory );
        services.TryAddSingleton<SqliteRecordStore>( provider => new SqliteRecordStore(
            provider.GetRequiredService<SqliteConnectionFactory>(),
            provider.GetRequiredService<SqliteMigrationOptions>(),
            provider.GetRequiredService<ILogger<SqliteRecordStore>>() ) );
        services.TryAddSingleton( provider => new SqliteMigrationRunner(
            provider.GetRequiredService<SqliteRecordStore>(),
            provider.GetRequiredService<SqliteMigrationOptions>(),
            provider.GetRequiredService<ILoggerFactory>() ) );

        // Legacy single-provider aliases (per ADR-0023 amendment F1).
        // RegisterBaseAliases installs MigrationOptions / IMigrationRecordStore /
        // MigrationRunner pointing at this provider when called first;
        // replaces them with throwing factories naming both providers when
        // a second Add{Provider}Migrations call follows.
        services.RegisterBaseAliases(
            "Sqlite",
            provider => provider.GetRequiredService<SqliteMigrationOptions>(),
            provider => provider.GetRequiredService<SqliteRecordStore>(),
            provider => provider.GetRequiredService<SqliteMigrationRunner>() );

        services.AddTransient( typeof( SqliteResourceRunner<> ) );

        // No SquashStrategyDescriptor is registered. The ledger primitives squash
        // reconciliation needs are implemented on SqliteRecordStore, but squash code
        // generation -- snapshot capture, statement splitting and classification,
        // topology signature -- has no SQLite implementation in this release, so the
        // provider does not claim the capability.

        return services;
    }

    private static IEnumerable<T> GetEnumerable<T>( this IConfiguration config, string key )
        => config.GetSection( key ).Get<IEnumerable<T>>() ?? [];
}
