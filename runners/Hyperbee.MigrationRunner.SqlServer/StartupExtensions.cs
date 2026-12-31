using Hyperbee.Migrations.Providers.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Hyperbee.MigrationRunner.SqlServer;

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

    public static IServiceCollection AddSqlServerProvider( this IServiceCollection services, IConfiguration config, ILogger logger = null )
    {
        var connectionString = config["SqlServer:ConnectionString"]; // from appsettings.<ENV>.json

        if ( string.IsNullOrWhiteSpace( connectionString ) )
            throw new InvalidOperationException( "No database is configured. Set `SqlServer:ConnectionString`, or pass `--connection \"Server=...;Database=...\"`." );

        //Note: do not log sensitive data
        //logger?.Information( $"Connecting to `{connectionString}`." );

        services.AddSqlServerConnection( connectionString );

        return services;
    }

    public static IServiceCollection AddSqlServerMigrations( this IServiceCollection services, IConfiguration config )
    {
        var profiles = config.GetSection( "Migrations:Profiles" ).Get<List<string>>() ?? [];

        services.AddSqlServerMigrations( c =>
        {
            c.Profiles = profiles;
            c.LockingEnabled = config.GetValue( "Migrations:Lock:Enabled", c.LockingEnabled );
            c.LockName = config.GetValue( "Migrations:Lock:Name", c.LockName );
            c.LockMaxLifetime = TimeSpan.FromSeconds( config.GetValue( "Migrations:Lock:MaxLifetime", c.LockMaxLifetime.TotalSeconds ) );

            c.SchemaName = config.GetValue( "Migrations:SchemaName", c.SchemaName );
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
