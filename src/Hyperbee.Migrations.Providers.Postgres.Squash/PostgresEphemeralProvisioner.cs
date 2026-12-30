using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Hyperbee.Migrations.Squash;
using Npgsql;
using Testcontainers.PostgreSql;

namespace Hyperbee.Migrations.Providers.Postgres.Squash;

/// <summary>
/// Default Postgres <see cref="IEphemeralProvisioner"/>: spins an ephemeral
/// <c>postgres:&lt;server-major&gt;-alpine</c> container via
/// <see cref="PostgreSqlBuilder"/> (per ADR-0019 A10 server-version matched).
/// Reads <c>server-major</c> from the hints dictionary; defaults to <c>16</c>. The hint
/// <c>engine</c> asks for CockroachDB or YugabyteDB instead, and <c>image</c> names their image.
/// </summary>
public sealed class PostgresEphemeralProvisioner : IEphemeralProvisioner
{
    // The server reports its version, but not the build number that its image tag needs.
    private const string DefaultYugabyteDbImage = "yugabytedb/yugabyte:2025.2.9.1-b3";

    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes( 5 );

    public async Task<IEphemeralFixture> ProvisionAsync(
        IReadOnlyDictionary<string, string> hints,
        CancellationToken cancellationToken )
    {
        switch ( Hint( "engine", PostgresEngine.Postgres ) )
        {
            case PostgresEngine.CockroachDb:
                return await StartCockroachDbAsync( Hint( "image", $"cockroachdb/cockroach:{Hint( "engine-version", "latest" )}" ), cancellationToken ).ConfigureAwait( false );
            case PostgresEngine.YugabyteDb:
                return await StartYugabyteDbAsync( Hint( "image", DefaultYugabyteDbImage ), cancellationToken ).ConfigureAwait( false );
        }

        var image = $"postgres:{Hint( "server-major", "16" )}-alpine";

        var container = new PostgreSqlBuilder( image )
            .WithDatabase( "squashdb" )
            .WithUsername( "squash" )
            .WithPassword( "squash" )
            .WithCleanUp( true )
            .Build();

        await container.StartAsync( cancellationToken ).ConfigureAwait( false );
        return new PostgresEphemeralFixture( container, container.GetConnectionString() );

        string Hint( string name, string defaultValue ) =>
            hints != null && hints.TryGetValue( name, out var value ) && !string.IsNullOrWhiteSpace( value ) ? value : defaultValue;
    }

    private static async Task<IEphemeralFixture> StartCockroachDbAsync( string image, CancellationToken cancellationToken )
    {
        const int port = 26257;

        var container = await StartAsync( new ContainerBuilder( image )
            .WithCommand( "start-single-node", "--insecure", "--store=type=mem,size=1GiB" )
            .WithPortBinding( port, assignRandomHostPort: true )
            .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer()
                .UntilCommandIsCompleted( ["./cockroach", "sql", "--insecure", "-e", "SELECT 1"], wait => wait.WithTimeout( StartTimeout ) ) ), cancellationToken ).ConfigureAwait( false );

        // CockroachDB writes the name of the database into views. A name that nothing else
        // contains can be taken out again.
        var database = $"squash_{Guid.NewGuid():N}";
        var connectionString = $"Host={container.Hostname};Port={container.GetMappedPublicPort( port )};Username=root;SSL Mode=Disable;Database=";

        await using ( var dataSource = NpgsqlDataSource.Create( connectionString + "defaultdb" ) )
        await using ( var command = dataSource.CreateCommand( $"CREATE DATABASE {database}" ) )
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );

        return new PostgresEphemeralFixture( container, connectionString + database );
    }

    private static async Task<IEphemeralFixture> StartYugabyteDbAsync( string image, CancellationToken cancellationToken )
    {
        const int port = 5433;

        var container = await StartAsync( new ContainerBuilder( image )
            .WithCommand( "bin/yugabyted", "start", "--background=false" )
            .WithPortBinding( port, assignRandomHostPort: true )
            .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer()
                .UntilCommandIsCompleted( ["bash", "-c", "bin/ysqlsh -h $(hostname) -c 'SELECT 1'"], wait => wait.WithTimeout( StartTimeout ) ) ), cancellationToken ).ConfigureAwait( false );

        return new PostgresEphemeralFixture(
            container, $"Host={container.Hostname};Port={container.GetMappedPublicPort( port )};Username=yugabyte;Password=yugabyte;Database=yugabyte" );
    }

    private static async Task<IContainer> StartAsync( ContainerBuilder builder, CancellationToken cancellationToken )
    {
        var container = builder.WithCleanUp( true ).Build();
        await container.StartAsync( cancellationToken ).ConfigureAwait( false );
        return container;
    }
}

/// <summary>
/// Postgres-specific fixture exposing the underlying
/// <see cref="IContainer"/> so the capture orchestrator can run
/// <c>pg_dump</c> via <c>docker exec</c>. Disposal tears down the container.
/// </summary>
public class PostgresEphemeralFixture : IEphemeralFixture
{
    public IContainer Container { get; }
    public string ConnectionString { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }

    public PostgresEphemeralFixture( IContainer container, string connectionString )
    {
        Container = container;
        ConnectionString = connectionString;
        var settings = new NpgsqlConnectionStringBuilder( connectionString );
        Metadata = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
        {
            ["hostname"] = container.Hostname,
            ["database"] = settings.Database,
            ["username"] = settings.Username
        };
    }

    public virtual ValueTask DisposeAsync() => Container.DisposeAsync();
}
