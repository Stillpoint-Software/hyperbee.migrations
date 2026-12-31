using System.Net;
using Cassandra;
using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Hyperbee.Migrations.Integration.Tests.Cassandra.Resources;
using Hyperbee.Migrations.Providers.Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests.Cassandra;

#if INTEGRATIONS

// What one node cannot show: runners that talk to different nodes, and a node that is down.
[TestClass]
// LocalOnly (ADR-0031): three nodes, which take a minute or two to form a cluster.
[TestCategory( "LocalOnly" )]
[TestCategory( "MultiNode" )]
[DoNotParallelize]
public class CassandraMultiNodeIntegrationTests
{
    private const int Port = 9042;
    private static readonly string[] Tokens = ["-9223372036854775808", "-3074457345618258603", "3074457345618258602"];

    [TestMethod]
    public async Task Runners_on_a_cluster_apply_each_migration_once_also_when_a_node_is_down()
    {
        await using var network = new NetworkBuilder().WithName( $"cassandra-{Guid.NewGuid():N}" ).WithCleanUp( true ).Build();
        await network.CreateAsync();

        var nodes = new List<IContainer>();

        // One after another, as Cassandra wants nodes to join.
        foreach ( var token in Tokens )
        {
            var node = Node( network, $"node{nodes.Count + 1}", token );
            nodes.Add( node );
            await node.StartAsync();
        }

        try
        {
            await Task.WhenAll( Enumerable.Range( 0, 6 ).Select( _ => RunAsync( nodes, typeof( CreateShop ), typeof( SeedShop ) ) ) );

            using ( var cluster = Connect( nodes ) )
            using ( var session = await cluster.ConnectAsync() )
            {
                Assert.AreEqual( 3, cluster.AllHosts().Count( host => host.IsUp ) );
                Assert.AreEqual( 2, session.Execute( "SELECT * FROM migration.ledger" ).Count() );
                Assert.AreEqual( 0, session.Execute( "SELECT * FROM migration.ledger_lock" ).Count() );
                StringAssert.Contains( cluster.Metadata.GetKeyspace( "migration" ).AsCqlQuery(), "'3'" );
            }

            await nodes[2].StopAsync();
            nodes.RemoveAt( 2 );

            await Task.WhenAll( Enumerable.Range( 0, 3 ).Select( _ => RunAsync( nodes, typeof( CreateShop ), typeof( SeedShop ), typeof( AddSettings ) ) ) );

            using ( var cluster = Connect( nodes ) )
            using ( var session = await cluster.ConnectAsync() )
            {
                Assert.AreEqual( 3, session.Execute( new SimpleStatement( "SELECT * FROM migration.ledger" ).SetConsistencyLevel( ConsistencyLevel.Quorum ) ).Count() );
                Assert.AreEqual( 0, session.Execute( "SELECT * FROM settings.items" ).Count() );
            }
        }
        finally
        {
            foreach ( var node in nodes )
                await node.DisposeAsync();
        }
    }

    // A session of its own for each runner, as in separate processes.
    private static async Task RunAsync( IReadOnlyList<IContainer> nodes, params Type[] migrations )
    {
        using var cluster = Connect( nodes );

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
        services.AddSingleton( await cluster.ConnectAsync() );
        services.AddCassandraMigrations( options =>
        {
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( CassandraFixture.Profile );
        } );

        await using var provider = services.BuildServiceProvider();
        await provider.GetRequiredService<CassandraMigrationRunner>().RunAsync();
    }

    private static IContainer Node( DotNet.Testcontainers.Networks.INetwork network, string name, string token ) =>
        new ContainerBuilder( CassandraEphemeralProvisioner.DefaultImage )
            .WithNetwork( network )
            .WithNetworkAliases( name )
            .WithPortBinding( Port, true )
            .WithEnvironment( "CASSANDRA_SEEDS", "node1" )
            .WithEnvironment( "CASSANDRA_DC", CassandraTestServer.DataCenter )
            .WithEnvironment( "CASSANDRA_ENDPOINT_SNITCH", "GossipingPropertyFileSnitch" )
            .WithEnvironment( "CASSANDRA_NUM_TOKENS", "1" )
            .WithEnvironment( "MAX_HEAP_SIZE", "1G" )
            .WithEnvironment( "HEAP_NEWSIZE", "256M" )
            // There is no data to copy, so a node need not wait long before it joins.
            .WithEnvironment( "JVM_OPTS", $"-Dcassandra.initial_token={token} -Dcassandra.ring_delay_ms=5000" )
            .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer().UntilCommandIsCompleted( ["cqlsh", "-e", "SELECT key FROM system.local"],
                strategy => strategy.WithTimeout( TimeSpan.FromMinutes( 5 ) ) ) )
            .WithCleanUp( true )
            .Build();

    private static Cluster Connect( IReadOnlyList<IContainer> nodes ) =>
        Cluster.Builder()
            .AddContactPoints( nodes.Select( node => new IPEndPoint( IPAddress.Loopback, node.GetMappedPublicPort( Port ) ) ) )
            .WithAddressTranslator( new MappedPorts( nodes.ToDictionary( node => node.IpAddress, node => node.GetMappedPublicPort( Port ) ) ) )
            .Build();

    // The nodes tell each other's addresses in the Docker network, which the tests cannot reach.
    private sealed class MappedPorts( Dictionary<string, ushort> ports ) : IAddressTranslator
    {
        public IPEndPoint Translate( IPEndPoint address ) =>
            ports.TryGetValue( address.Address.ToString(), out var port ) ? new IPEndPoint( IPAddress.Loopback, port ) : address;
    }

    private sealed class MigrationSet( Type[] types ) : System.Reflection.Assembly
    {
        public override Type[] GetTypes() => types;
    }
}

[Migration( 9000, null, null, true, CassandraFixture.Profile )]
public class AddSettings( ISession session ) : CqlMigration( session,
    "CREATE KEYSPACE settings WITH replication = {'class': 'NetworkTopologyStrategy', 'eu-west': 3}",
    "CREATE TABLE settings.items (name text PRIMARY KEY, value text)" );

#endif
