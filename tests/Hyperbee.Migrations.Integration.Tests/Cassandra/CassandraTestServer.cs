using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Squash;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Integration.Tests.Cassandra;

#if INTEGRATIONS

// One container of each image for the whole test run.
public sealed class CassandraTestServer( string image )
{
    public const string DataCenter = "eu-west";

    public static readonly CassandraTestServer Cassandra = new( CassandraEphemeralProvisioner.DefaultImage );
    public static readonly CassandraTestServer Scylla = new( "scylladb/scylla:2025.1" );

    private readonly Lazy<Task<string>> _connectionString = new( async () =>
        ( await new CassandraEphemeralProvisioner().ProvisionAsync(
            new Dictionary<string, string> { ["image"] = image, ["datacenter"] = DataCenter }, default ) ).ConnectionString );

    public Task<string> ConnectionStringAsync() => _connectionString.Value;

    public async Task<ISession> ConnectAsync() =>
        await CassandraClusterFactory.Create( await ConnectionStringAsync() ).ConnectAsync();

    // Leaves the server as empty as a new one.
    public static async Task ClearAsync( ISession session )
    {
        var keyspaces = await session.ExecuteAsync( new SimpleStatement( "SELECT keyspace_name FROM system_schema.keyspaces" ) );

        foreach ( var name in keyspaces.Select( row => row.GetValue<string>( 0 ) ).Where( name => !name.StartsWith( "system" ) ).ToArray() )
            await session.ExecuteAsync( new SimpleStatement( $"DROP KEYSPACE \"{name}\"" ) );
    }
}

// Hands out a few servers in turn, each one empty, which is much faster than new containers.
public sealed class CassandraServerPool( string image, int size ) : IEphemeralProvisioner
{
    private readonly SemaphoreSlim _free = new( size );
    private readonly System.Collections.Concurrent.ConcurrentBag<string> _servers = [];

    public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken )
    {
        await _free.WaitAsync( cancellationToken );

        if ( !_servers.TryTake( out var connectionString ) )
            connectionString = ( await new CassandraEphemeralProvisioner().ProvisionAsync(
                new Dictionary<string, string> { ["image"] = image, ["datacenter"] = CassandraTestServer.DataCenter }, cancellationToken ) ).ConnectionString;

        return new Fixture( connectionString, async () =>
        {
            using var cluster = CassandraClusterFactory.Create( connectionString );
            using var session = await cluster.ConnectAsync();
            await CassandraTestServer.ClearAsync( session );
            _servers.Add( connectionString );
            _free.Release();
        } );
    }

    private sealed class Fixture( string connectionString, Func<Task> giveBack ) : IEphemeralFixture
    {
        public string ConnectionString => connectionString;
        public IReadOnlyDictionary<string, string> Metadata { get; } = new Dictionary<string, string>();
        public ValueTask DisposeAsync() => new( giveBack() );
    }
}

#endif
