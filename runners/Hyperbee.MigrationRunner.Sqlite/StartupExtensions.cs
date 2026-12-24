using Hyperbee.Migrations.Providers.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Hyperbee.MigrationRunner.Sqlite;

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

    public static IServiceCollection AddSqliteProvider( this IServiceCollection services, IConfiguration config, ILogger logger = null )
    {
        var connectionString = config["Sqlite:ConnectionString"]; // from appsettings.<ENV>.json

        if ( string.IsNullOrWhiteSpace( connectionString ) )
            throw new InvalidOperationException( "No database is configured. Set `Sqlite:ConnectionString`, or pass `--connection \"Data Source=app.db\"`." );

        //Note: do not log sensitive data
        //logger?.Information( $"Connecting to `{connectionString}`." );

        services.AddSqliteConnection( connectionString );

        return services;
    }

    public static IServiceCollection AddSqliteMigrations( this IServiceCollection services, IConfiguration config )
    {
        var profiles = config.GetSection( "Migrations:Profiles" ).Get<List<string>>() ?? [];

        services.AddSqliteMigrations( c =>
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
