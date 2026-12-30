using Amazon.DynamoDBv2;
using Hyperbee.Migrations.Providers.DynamoDB;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace Hyperbee.MigrationRunner.DynamoDB;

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

    public static IServiceCollection AddDynamoDBProvider( this IServiceCollection services, IConfiguration config, ILogger logger = null )
    {
        var connectionString = config["DynamoDB:ConnectionString"]; // from appsettings.<ENV>.json

        if ( string.IsNullOrWhiteSpace( connectionString ) )
            throw new InvalidOperationException( "No connection is configured. Set `DynamoDB:ConnectionString`, or pass `--connection \"Region=us-east-1\"`." );

        //Note: do not log sensitive data
        //logger?.Information( $"Connecting to `{connectionString}`." );

        services.AddSingleton<IAmazonDynamoDB>( _ => DynamoDBClientFactory.Create( connectionString ) );

        return services;
    }

    public static IServiceCollection AddDynamoDBMigrations( this IServiceCollection services, IConfiguration config )
    {
        var profiles = config.GetSection( "Migrations:Profiles" ).Get<List<string>>() ?? [];

        services.AddDynamoDBMigrations( c =>
        {
            c.Profiles = profiles;
            c.LockingEnabled = config.GetValue( "Migrations:Lock:Enabled", c.LockingEnabled );
            c.LockName = config.GetValue( "Migrations:Lock:Name", c.LockName );
            c.LockMaxLifetime = TimeSpan.FromSeconds( config.GetValue( "Migrations:Lock:MaxLifetime", c.LockMaxLifetime.TotalSeconds ) );

            c.TableName = config.GetValue( "Migrations:TableName", c.TableName );
        } );

        return services;
    }
}

internal static class ConfigurationHelper
{
    internal static string EnvironmentAppSettingsName => $"appsettings.{Environment.GetEnvironmentVariable( "DOTNET_ENVIRONMENT" ) ?? "Development"}.json";
}
