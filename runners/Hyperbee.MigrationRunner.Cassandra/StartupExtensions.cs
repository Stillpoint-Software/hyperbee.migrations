using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Hyperbee.MigrationRunner.Cassandra;

internal static class StartupExtensions
{
    internal static IConfigurationBuilder AddAppSettingsFile( this IConfigurationBuilder builder )
    {
        return builder
            .AddJsonFile( "appsettings.json", optional: false, reloadOnChange: true );
    }

    internal static IConfigurationBuilder AddAppSettingsEnvironmentFile( this IConfigurationBuilder builder )
    {
        return builder
            .AddJsonFile( ConfigurationHelper.EnvironmentAppSettingsName, optional: true );
    }

    public static IServiceCollection AddCassandraProvider( this IServiceCollection services, IConfiguration config, ILogger logger = null )
    {
        var connectionString = config["Cassandra:ConnectionString"]; // from appsettings.<ENV>.json

        if ( string.IsNullOrWhiteSpace( connectionString ) )
            throw new InvalidOperationException( "No connection is configured. Set `Cassandra:ConnectionString`, or pass `--connection \"Contact Points=localhost\"`." );

        //Note: do not log sensitive data
        //logger?.Information( $"Connecting to `{connectionString}`." );

        services.AddSingleton<ICluster>( _ => CassandraClusterFactory.Create( connectionString ) );
        services.AddSingleton( provider => provider.GetRequiredService<ICluster>().Connect() );

        return services;
    }

    public static IServiceCollection AddCassandraMigrations( this IServiceCollection services, IConfiguration config )
    {
        var profiles = config.GetSection( "Migrations:Profiles" ).Get<List<string>>() ?? [];

        services.AddCassandraMigrations( c =>
        {
            c.Profiles = profiles;
            c.LockingEnabled = config.GetValue( "Migrations:Lock:Enabled", c.LockingEnabled );
            c.LockName = config.GetValue( "Migrations:Lock:Name", c.LockName );
            c.LockMaxLifetime = TimeSpan.FromSeconds( config.GetValue( "Migrations:Lock:MaxLifetime", c.LockMaxLifetime.TotalSeconds ) );

            c.Keyspace = config.GetValue( "Migrations:Keyspace", c.Keyspace );
            c.TableName = config.GetValue( "Migrations:TableName", c.TableName );
        } );

        return services;
    }
}

internal static class ConfigurationHelper
{
    internal static string EnvironmentAppSettingsName => $"appsettings.{Environment.GetEnvironmentVariable( "DOTNET_ENVIRONMENT" ) ?? "Development"}.json";
}
