using FluentAssertions;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Providers.SqlServer;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.SqlServer;

// Nothing here opens a connection: SqlClient connects on Open, not on construction.
[TestClass]
public class SqlServerRegistrationTests
{
    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddSqlServerConnection( "Server=localhost;Integrated Security=true" );
        return services;
    }

    [TestMethod]
    public void Base_types_resolve_to_the_only_provider()
    {
        using var host = Services().AddSqlServerMigrations().BuildServiceProvider();

        host.GetRequiredService<MigrationRunner>().Should().BeSameAs( host.GetRequiredService<SqlServerMigrationRunner>() );
        host.GetRequiredService<MigrationOptions>().Should().BeSameAs( host.GetRequiredService<SqlServerMigrationOptions>() );
        host.GetRequiredService<IMigrationRecordStore>().Should().BeAssignableTo<ITransactionalRecordStore>();
    }

    [TestMethod]
    public void Base_runner_throws_and_names_both_providers_when_there_are_two()
    {
        var services = Services();
        services.AddSingleton( Npgsql.NpgsqlDataSource.Create( "Host=localhost" ) );
        services.AddSqlServerMigrations();
        services.AddPostgresMigrations();
        using var host = services.BuildServiceProvider();

        host.GetRequiredService<SqlServerMigrationRunner>().Should().NotBeNull();
        host.Invoking( x => x.GetRequiredService<MigrationRunner>() )
            .Should().Throw<InvalidOperationException>().WithMessage( "*SqlServer*" ).WithMessage( "*Postgres*" );
    }

    [TestMethod]
    public void Migrations_come_from_the_calling_assembly_by_default()
    {
        using var host = Services().AddSqlServerMigrations().BuildServiceProvider();

        host.GetRequiredService<SqlServerMigrationOptions>().Assemblies
            .Should().Equal( typeof( SqlServerRegistrationTests ).Assembly );
    }

    [TestMethod]
    [DataRow( "bad name" )]
    [DataRow( "x];DROP TABLE users;--" )]
    [DataRow( "" )]
    [DataRow( null )]
    public void Names_that_are_not_plain_identifiers_are_refused( string name )
    {
        foreach ( var configure in new Action<SqlServerMigrationOptions>[]
        {
            options => options.SchemaName = name,
            options => options.TableName = name,
            options => options.LockName = name,
            options => options.ReplacesName = name
        } )
        {
            using var host = Services().AddSqlServerMigrations( configure ).BuildServiceProvider();

            host.Invoking( x => x.GetRequiredService<SqlServerMigrationRunner>() ).Should().Throw<ArgumentException>();
        }
    }

    [TestMethod]
    [DataRow( "" )]
    [DataRow( null )]
    public void Connection_string_is_required( string connectionString )
    {
        new ServiceCollection().Invoking( x => x.AddSqlServerConnection( connectionString ) ).Should().Throw<ArgumentException>();
    }
}
