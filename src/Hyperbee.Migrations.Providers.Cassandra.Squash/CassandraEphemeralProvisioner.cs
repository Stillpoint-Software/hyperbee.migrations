using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Cassandra.Squash;

/// <summary>
/// Starts an empty single-node container. The hint <c>image</c> selects another version, or
/// ScyllaDB, and <c>datacenter</c> names the data center that the migrations replicate to.
/// </summary>
public sealed class CassandraEphemeralProvisioner : IEphemeralProvisioner
{
    public const string DefaultImage = "cassandra:5.0";
    public const string DefaultDataCenter = "datacenter1";

    private const ushort Port = 9042;

    public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken )
    {
        var image = Hint( hints, "image" ) ?? DefaultImage;
        var dataCenter = Hint( hints, "datacenter" ) ?? DefaultDataCenter;

        var builder = new ContainerBuilder( image )
            .WithCleanUp( true )
            .WithPortBinding( Port, true )
            .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer().UntilCommandIsCompleted( ["cqlsh", "-e", "SELECT key FROM system.local"],
                // Without a limit, a server that cannot start would be waited for forever.
                strategy => strategy.WithTimeout( TimeSpan.FromMinutes( 5 ) ) ) );

        var container = (image.Contains( "scylla", StringComparison.OrdinalIgnoreCase )
            ? Scylla( builder, dataCenter )
            : Cassandra( builder, dataCenter )).Build();

        try
        {
            await container.StartAsync( cancellationToken ).ConfigureAwait( false );
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait( false );
            throw;
        }

        return new Fixture( container );
    }

    // Views and functions are off by default, and a migration may use them. A node that is
    // alone has nobody to wait for, which makes the start much faster.
    private static ContainerBuilder Cassandra( ContainerBuilder builder, string dataCenter ) => builder
        .WithEnvironment( "CASSANDRA_DC", dataCenter )
        .WithEnvironment( "CASSANDRA_ENDPOINT_SNITCH", "GossipingPropertyFileSnitch" )
        .WithEnvironment( "CASSANDRA_NUM_TOKENS", "1" )
        .WithEnvironment( "MAX_HEAP_SIZE", "1G" )
        .WithEnvironment( "HEAP_NEWSIZE", "256M" )
        .WithEnvironment( "JVM_OPTS", "-Dcassandra.skip_wait_for_gossip_to_settle=0 -Dcassandra.initial_token=0" )
        .WithEntrypoint( "sh", "-c",
            "sed -i -E 's/^((enable_)?(user_defined_functions|materialized_views)(_enabled)?): false/\\1: true/' /etc/cassandra/cassandra.yaml " +
            "&& exec docker-entrypoint.sh cassandra -f" );

    // One server would otherwise reserve most of what Linux allows for asynchronous I/O
    // (fs.aio-max-nr), and the squash starts two of them together.
    private static ContainerBuilder Scylla( ContainerBuilder builder, string dataCenter ) => builder
        .WithEnvironment( "DATA_CENTER", dataCenter )
        .WithEntrypoint( "sh", "-c",
            "printf 'dc=%s\\nrack=rack1\\n' \"$DATA_CENTER\" > /etc/scylla/cassandra-rackdc.properties && exec /docker-entrypoint.py " +
            "--smp 1 --memory 1G --overprovisioned 1 --developer-mode 1 --skip-wait-for-gossip-to-settle 0 " +
            "--max-networking-io-control-blocks 1000 --endpoint-snitch GossipingPropertyFileSnitch" );

    private static string Hint( IReadOnlyDictionary<string, string> hints, string key ) =>
        hints != null && hints.TryGetValue( key, out var value ) && !string.IsNullOrWhiteSpace( value ) ? value : null;

    private sealed class Fixture( IContainer container ) : IEphemeralFixture
    {
        // An address, because the driver would try every address of the name `localhost`.
        public string ConnectionString { get; } =
            $"Contact Points={(container.Hostname == "localhost" ? "127.0.0.1" : container.Hostname)};Port={container.GetMappedPublicPort( Port )}";

        public IReadOnlyDictionary<string, string> Metadata { get; } = new Dictionary<string, string>();

        public ValueTask DisposeAsync() => container.DisposeAsync();
    }
}
