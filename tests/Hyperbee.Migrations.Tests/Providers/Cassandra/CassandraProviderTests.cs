using System;
using System.Threading.Tasks;
using Cassandra;
using FluentAssertions;
using Hyperbee.Migrations.Providers.Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Parsers;
using Hyperbee.Migrations.Providers.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;

namespace Hyperbee.Migrations.Tests.Providers.Cassandra;

// Nothing here opens a connection.
[TestClass]
public class CassandraProviderTests
{
    // ---- registration -------------------------------------------------------

    private static ServiceCollection Services()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddSingleton( Substitute.For<ISession>() );
        return services;
    }

    [TestMethod]
    public void Base_types_resolve_to_the_only_provider()
    {
        using var host = Services().AddCassandraMigrations().BuildServiceProvider();

        host.GetRequiredService<MigrationRunner>().Should().BeSameAs( host.GetRequiredService<CassandraMigrationRunner>() );
        host.GetRequiredService<MigrationOptions>().Should().BeSameAs( host.GetRequiredService<CassandraMigrationOptions>() );
        host.GetRequiredService<IMigrationRecordStore>().Should().NotBeAssignableTo<ITransactionalRecordStore>( "Cassandra cannot roll a table back" );
        host.GetRequiredService<CassandraMigrationOptions>().Assemblies.Should().Equal( typeof( CassandraProviderTests ).Assembly );
    }

    [TestMethod]
    public void Base_runner_throws_and_names_both_providers_when_there_are_two()
    {
        var services = Services();
        services.AddSingleton( Npgsql.NpgsqlDataSource.Create( "Host=localhost" ) );
        services.AddCassandraMigrations();
        services.AddPostgresMigrations();
        using var host = services.BuildServiceProvider();

        host.GetRequiredService<CassandraMigrationRunner>().Should().NotBeNull();
        host.Invoking( x => x.GetRequiredService<MigrationRunner>() )
            .Should().Throw<InvalidOperationException>().WithMessage( "*Cassandra*" ).WithMessage( "*Postgres*" );
    }

    // ---- ledger -------------------------------------------------------------

    [TestMethod]
    public async Task Start_up_waits_when_a_node_does_not_know_a_new_table_yet()
    {
        // The second error is one that start-up does not wait for, so it ends the test.
        var session = Substitute.For<ISession>();
        session.ExecuteAsync( Arg.Any<IStatement>() ).Returns<RowSet>(
            _ => throw new ServerErrorException( "java.lang.IllegalArgumentException: Unknown CF 52baaf00-0577-11f2-a62e-a146fd91991c" ),
            _ => throw new UnauthorizedException( "no permission" ) );
        var store = new CassandraRecordStore( session, new CassandraMigrationOptions(), NullLogger<CassandraRecordStore>.Instance );

        var act = () => store.InitializeAsync();

        await act.Should().ThrowAsync<UnauthorizedException>();
    }

    // ---- connection string --------------------------------------------------

    [TestMethod]
    [DataRow( "Contact Points=127.0.0.1;Port=9999", false )]
    [DataRow( "Contact Points=127.0.0.1;Port=9999;Ssl=true", true )]
    [DataRow( "ssl=False;Contact Points=127.0.0.1;Port=9999", false )]
    public void A_connection_string_can_ask_for_encryption( string connectionString, bool encrypted )
    {
        using var cluster = CassandraClusterFactory.Create( connectionString );

        cluster.Configuration.ProtocolOptions.Port.Should().Be( 9999 );
        (cluster.Configuration.ProtocolOptions.SslOptions != null).Should().Be( encrypted );
    }

    [TestMethod]
    public void A_misspelled_key_is_refused()
    {
        var act = () => CassandraClusterFactory.Create( "Contact Points=127.0.0.1;Sssl=true" );

        act.Should().Throw<ArgumentException>().WithMessage( "*sssl*" );
    }

    // ---- scripts ------------------------------------------------------------

    [TestMethod]
    [DataRow( "a; b;", "a|b", DisplayName = "the last semicolon is optional" )]
    [DataRow( "a;\r\n\r\nb", "a|b", DisplayName = "line ends" )]
    [DataRow( ";; -- only\n // comments;\n /* here; */ ;", "", DisplayName = "nothing to run" )]
    [DataRow( "a -- x; y\nb;", "a  \nb", DisplayName = "a comment inside a statement" )]
    [DataRow( "a 'x;''y--' b; c", "a 'x;''y--' b|c", DisplayName = "text" )]
    [DataRow( "a \"x;\"\"y\" b; c", "a \"x;\"\"y\" b|c", DisplayName = "a quoted name" )]
    [DataRow( "f $$ x; '; $$; c", "f $$ x; '; $$|c", DisplayName = "a function body" )]
    [DataRow( "begin unlogged batch a; b; apply batch; c", "begin unlogged batch a; b; apply batch|c", DisplayName = "a batch" )]
    [DataRow( "BEGIN BATCH a 'APPLY BATCH'; b; APPLY\n BATCH; c", "BEGIN BATCH a 'APPLY BATCH'; b; APPLY\n BATCH|c", DisplayName = "a batch that writes about batches" )]
    [DataRow( "a 'never closed; b", "a 'never closed; b", DisplayName = "text without an end" )]
    public void A_script_is_split_into_statements( string script, string statements ) =>
        string.Join( "|", CqlScript.Split( script ) ).Should().Be( statements );

    [TestMethod]
    public void Use_is_refused()
    {
        var act = () => CqlScript.Split( "-- first\nuse shop; SELECT 1" );

        act.Should().Throw<MigrationException>().WithMessage( "*`use shop`*" );
    }
}
