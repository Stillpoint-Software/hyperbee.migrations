using DotNet.Testcontainers.Builders;
using Testcontainers.PostgreSql;

namespace Hyperbee.Migrations.Integration.Tests.Container.Postgres;

public class PostgresTestContainer
{
    public static IDbConnection Connection { get; set; }
    public static INetwork Network { get; set; }

    private static IAsyncDisposable _container;

    // Disposes what Initialize started, for the assembly cleanup. Safe to call
    // when Initialize never ran, because HYPERBEE_TESTS_PROVIDERS_ONLY skips
    // most providers on any given run.
    public static async Task Shutdown()
    {
        if ( _container != null )
            await _container.DisposeAsync().ConfigureAwait( false );
        if ( Network != null )
            await Network.DisposeAsync().ConfigureAwait( false );

        _container = null;
        Network = null;
        Connection = null;
    }

    public static async Task Initialize( TestContext context )
    {
        // TODO: clean up
        //  - Allow for configuration of ports and settings
        //  - Create IDbConnection cleanly with DI helpers

        var cancellationToken = context.CancellationTokenSource.Token;

        var network = new NetworkBuilder()
            .WithName( Guid.NewGuid().ToString( "D" ) )
            .WithCleanUp( true )
            .Build();

        await network.CreateAsync( cancellationToken )
            .ConfigureAwait( false );

        // No WaitStrategy override -- use the Testcontainers.PostgreSql
        // default, which runs `pg_isready` until success. The previous
        // UntilExternalTcpPortIsAvailable check is weaker than pg_isready:
        // Postgres opens its TCP port early in startup (before initdb's
        // postgres role + database creation completes), so a connect via
        // the TCP-port check can succeed and immediately get "Connection
        // reset by peer" during the SCRAM handshake. On a heavily loaded
        // CI runner the gap is wide enough to surface as test flakiness;
        // pg_isready waits for postgres to actually accept logins.
        var postgresContainer = new PostgreSqlBuilder( "postgres:15.1" )
            .WithNetwork( network )
            .WithNetworkAliases( "db" )
            .WithDatabase( "postgres" )
            .WithUsername( "test" )
            .WithPassword( "test" )
            // No fixed host port. Pinning 6543 made two overlapping runs fatal
            // to the whole assembly: a run starting while the previous run's
            // container still held the port died in [AssemblyInitialize] with
            // `Bind for 0.0.0.0:6543 failed: port is already allocated`, taking
            // every test with it. Measured at two of four back-to-back runs.
            // Shutdown above now closes that window, but nothing referenced the
            // number anyway -- callers go through the connection string below --
            // so Testcontainers assigns one.
            .WithCleanUp( true )
            .Build();

        await postgresContainer.StartAsync( cancellationToken )
            .ConfigureAwait( false );

        Connection = new Npgsql.NpgsqlConnection( postgresContainer.GetConnectionString() + ";Include Error Detail=true" );
        Network = network;
        _container = postgresContainer;
    }
}
