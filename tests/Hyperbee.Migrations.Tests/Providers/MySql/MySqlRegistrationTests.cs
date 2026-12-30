using FluentAssertions;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Providers.MySql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using MySqlConnector;

namespace Hyperbee.Migrations.Tests.Providers.MySql;

// Nothing here opens a connection: a data source connects on demand.
[TestClass]
public class MySqlRegistrationTests
{
    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddSingleton( _ => new MySqlDataSource( "Server=localhost" ) );
        return services;
    }

    [TestMethod]
    public void Base_types_resolve_to_the_only_provider()
    {
        using var host = Services().AddMySqlMigrations().BuildServiceProvider();

        host.GetRequiredService<MigrationRunner>().Should().BeSameAs( host.GetRequiredService<MySqlMigrationRunner>() );
        host.GetRequiredService<MigrationOptions>().Should().BeSameAs( host.GetRequiredService<MySqlMigrationOptions>() );
        host.GetRequiredService<IMigrationRecordStore>().Should().NotBeAssignableTo<ITransactionalRecordStore>( "MySQL cannot roll DDL back" );
    }

    [TestMethod]
    public void Base_runner_throws_and_names_both_providers_when_there_are_two()
    {
        var services = Services();
        services.AddSingleton( Npgsql.NpgsqlDataSource.Create( "Host=localhost" ) );
        services.AddMySqlMigrations();
        services.AddPostgresMigrations();
        using var host = services.BuildServiceProvider();

        host.GetRequiredService<MySqlMigrationRunner>().Should().NotBeNull();
        host.Invoking( x => x.GetRequiredService<MigrationRunner>() )
            .Should().Throw<InvalidOperationException>().WithMessage( "*MySql*" ).WithMessage( "*Postgres*" );
    }

    [TestMethod]
    public void Migrations_come_from_the_calling_assembly_by_default()
    {
        using var host = Services().AddMySqlMigrations().BuildServiceProvider();

        host.GetRequiredService<MySqlMigrationOptions>().Assemblies
            .Should().Equal( typeof( MySqlRegistrationTests ).Assembly );
    }

    [TestMethod]
    [DataRow( "bad name" )]
    [DataRow( "x`;DROP TABLE users;--" )]
    [DataRow( "" )]
    [DataRow( null )]
    public void Names_that_are_not_plain_identifiers_are_refused( string name )
    {
        foreach ( var configure in new Action<MySqlMigrationOptions>[]
        {
            options => options.TableName = name,
            options => options.LockName = name,
            options => options.ReplacesName = name
        } )
        {
            using var host = Services().AddMySqlMigrations( configure ).BuildServiceProvider();

            host.Invoking( x => x.GetRequiredService<MySqlMigrationRunner>() ).Should().Throw<ArgumentException>();
        }
    }
}
