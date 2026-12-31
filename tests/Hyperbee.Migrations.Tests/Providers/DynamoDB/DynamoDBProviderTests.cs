using System;
using System.Linq;
using Amazon.DynamoDBv2;
using FluentAssertions;
using Hyperbee.Migrations.Providers.DynamoDB;
using Hyperbee.Migrations.Providers.DynamoDB.Parsers;
using Hyperbee.Migrations.Providers.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.DynamoDB;

// Nothing here opens a connection.
[TestClass]
public class DynamoDBProviderTests
{
    // ---- registration -------------------------------------------------------

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddSingleton<IAmazonDynamoDB>( _ => DynamoDBClientFactory.Create( "ServiceUrl=http://localhost:1;AccessKey=a;SecretKey=b" ) );
        return services;
    }

    [TestMethod]
    public void Base_types_resolve_to_the_only_provider()
    {
        using var host = Services().AddDynamoDBMigrations().BuildServiceProvider();

        host.GetRequiredService<MigrationRunner>().Should().BeSameAs( host.GetRequiredService<DynamoDBMigrationRunner>() );
        host.GetRequiredService<MigrationOptions>().Should().BeSameAs( host.GetRequiredService<DynamoDBMigrationOptions>() );
        host.GetRequiredService<IMigrationRecordStore>().Should().NotBeAssignableTo<ITransactionalRecordStore>( "DynamoDB cannot roll a table back" );
        host.GetRequiredService<DynamoDBMigrationOptions>().Assemblies.Should().Equal( typeof( DynamoDBProviderTests ).Assembly );
    }

    [TestMethod]
    public void Base_runner_throws_and_names_both_providers_when_there_are_two()
    {
        var services = Services();
        services.AddSingleton( Npgsql.NpgsqlDataSource.Create( "Host=localhost" ) );
        services.AddDynamoDBMigrations();
        services.AddPostgresMigrations();
        using var host = services.BuildServiceProvider();

        host.GetRequiredService<DynamoDBMigrationRunner>().Should().NotBeNull();
        host.Invoking( x => x.GetRequiredService<MigrationRunner>() )
            .Should().Throw<InvalidOperationException>().WithMessage( "*DynamoDB*" ).WithMessage( "*Postgres*" );
    }

    // ---- connection string --------------------------------------------------

    [TestMethod]
    public void A_connection_string_selects_the_region_or_the_service_url()
    {
        using var aws = DynamoDBClientFactory.Create( "region=eu-west-1;AccessKey=a;SecretKey=b" );
        aws.Config.RegionEndpoint.SystemName.Should().Be( "eu-west-1" );
        aws.Config.ServiceURL.Should().BeNull();

        using var local = DynamoDBClientFactory.Create( "ServiceUrl=http://localhost:8000;AccessKey=a;SecretKey=b" );
        local.Config.ServiceURL.Should().StartWith( "http://localhost:8000" );
        local.Config.AuthenticationRegion.Should().Be( "us-east-1" );
    }

    [TestMethod]
    [DataRow( "Regoin=eu-west-1", "*regoin*" )]
    [DataRow( "Region=eu-west-1;Profile=no-such-profile-7d1f", "*no-such-profile-7d1f*" )]
    public void A_connection_string_with_a_mistake_is_refused( string connectionString, string message )
    {
        var act = () => DynamoDBClientFactory.Create( connectionString );

        act.Should().Throw<ArgumentException>().WithMessage( message );
    }

    // ---- statements ---------------------------------------------------------

    [TestMethod]
    public void A_script_is_read_in_order()
    {
        var script = """
            -- a comment
            create table my.table-1 { "KeySchema": [{ "AttributeName": "a;b" }] };
            UPDATE   TABLE "users" {};
            update time to live users { "Enabled": true };
            DROP TABLE users;
            UPDATE "table_a" SET x = 1 WHERE id = 'DROP TABLE users;';
            insert into users value {'id': '1'};
            DELETE FROM users WHERE id = '1'
            """;

        var statements = DynamoDBStatementParser.ParseScript( script );

        statements.Select( x => (x.Type, x.TableName) ).Should().Equal(
            (DynamoDBStatementType.CreateTable, "my.table-1"),
            (DynamoDBStatementType.UpdateTable, "users"),
            (DynamoDBStatementType.UpdateTimeToLive, "users"),
            (DynamoDBStatementType.DropTable, "users"),
            (DynamoDBStatementType.PartiQL, null),
            (DynamoDBStatementType.PartiQL, null),
            (DynamoDBStatementType.PartiQL, null) );
        statements[0].Body.Should().Contain( "a;b" );
        statements[4].Body.Should().Contain( "DROP TABLE users;" );
    }

    [TestMethod]
    [DataRow( "CREATE TABLE users" )]
    [DataRow( "UPDATE TABLE users" )]
    [DataRow( "UPDATE TIME TO LIVE users" )]
    [DataRow( "DROP TABLE users { }" )]
    [DataRow( "CREATE TABLE users ( id int )" )]
    [DataRow( "SELECT * FROM users" )]
    [DataRow( "CREATE INDEX i ON users" )]
    public void Anything_else_is_refused( string statement )
    {
        var act = () => DynamoDBStatementParser.ParseScript( statement );

        act.Should().Throw<MigrationException>().WithMessage( $"*{statement}*" );
    }
}
