using Hyperbee.Migrations.Providers.MySql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;
using Serilog;

namespace Hyperbee.MigrationRunner.MySql;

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

    public static IServiceCollection AddMySqlProvider( this IServiceCollection services, IConfiguration config, ILogger logger = null )
    {
        var connectionString = config["MySql:ConnectionString"]; // from appsettings.<ENV>.json

        if ( string.IsNullOrWhiteSpace( connectionString ) )
            throw new InvalidOperationException( "No database is configured. Set `MySql:ConnectionString`, or pass `--connection \"Server=...;Database=...\"`." );

        //Note: do not log sensitive data
        //logger?.Information( $"Connecting to `{connectionString}`." );

        services.AddSingleton( _ => new MySqlDataSource( connectionString ) );

        return services;
    }

    public static IServiceCollection AddMySqlMigrations( this IServiceCollection services, IConfiguration config )
    {
        var profiles = config.GetSection( "Migrations:Profiles" ).Get<List<string>>() ?? [];

        services.AddMySqlMigrations( c =>
        {
            c.Profiles = profiles;
            c.LockingEnabled = config.GetValue( "Migrations:Lock:Enabled", c.LockingEnabled );
            c.LockName = config.GetValue( "Migrations:Lock:Name", c.LockName );
            c.LockMaxLifetime = TimeSpan.FromSeconds( config.GetValue( "Migrations:Lock:MaxLifetime", c.LockMaxLifetime.TotalSeconds ) );

            c.TableName = config.GetValue( "Migrations:TableName", c.TableName );
            c.ReplacesName = config.GetValue( "Migrations:ReplacesName", c.ReplacesName );
        } );

        return services;
    }
}

internal static class ConfigurationHelper
{
    internal static string EnvironmentAppSettingsName => $"appsettings.{Environment.GetEnvironmentVariable( "DOTNET_ENVIRONMENT" ) ?? "Development"}.json";
}
