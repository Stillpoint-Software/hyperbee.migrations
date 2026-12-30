using DotNet.Testcontainers.Containers;
using Hyperbee.Migrations.Squash;
using MySqlConnector;
using Testcontainers.MariaDb;
using Testcontainers.MySql;

namespace Hyperbee.Migrations.Providers.MySql.Squash;

/// <summary>
/// Starts a MySQL or MariaDB container with an empty database. The hint <c>image</c> selects
/// the server and its version, and <c>collation</c> the collation of the database.
/// </summary>
public sealed class MySqlEphemeralProvisioner : IEphemeralProvisioner
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes( 5 );

    public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken )
    {
        var image = hints != null && hints.TryGetValue( "image", out var value ) && !string.IsNullOrWhiteSpace( value ) ? value : "mysql:8.4";
        var password = Guid.NewGuid().ToString( "N" );

        IDatabaseContainer container = image.IndexOf( "mariadb", StringComparison.OrdinalIgnoreCase ) >= 0
            ? new MariaDbBuilder( image ).WithUsername( "root" ).WithPassword( password ).WithCleanUp( true ).Build()
            : new MySqlBuilder( image ).WithUsername( "root" ).WithPassword( password ).WithCleanUp( true ).Build();

        // A server that cannot start would be waited for forever.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource( cancellationToken );
        timeout.CancelAfter( StartTimeout );

        try
        {
            await container.StartAsync( timeout.Token ).ConfigureAwait( false );
            return new Fixture( await CreateDatabaseAsync( container.GetConnectionString(), hints, cancellationToken ).ConfigureAwait( false ), container );
        }
        catch ( OperationCanceledException ex ) when ( !cancellationToken.IsCancellationRequested )
        {
            await container.DisposeAsync().ConfigureAwait( false );
            throw new TimeoutException( $"The container `{image}` was not ready after {StartTimeout.TotalMinutes} minutes.", ex );
        }
        catch
        {
            await container.DisposeAsync().ConfigureAwait( false );
            throw;
        }
    }

    // A name that no other database has, by which the scratch database is recognized.
    internal static async Task<string> CreateDatabaseAsync(
        string serverConnectionString, IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken )
    {
        var name = $"squash_{Guid.NewGuid():N}";
        var collate = hints != null && hints.TryGetValue( "collation", out var collation ) ? $" COLLATE {collation}" : "";

        await using var connection = new MySqlConnection( serverConnectionString );
        await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );
        await using var command = new MySqlCommand( $"CREATE DATABASE `{name}`{collate}", connection );
        await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );

        // A stored procedure with a user variable, such as @total, needs AllowUserVariables.
        return new MySqlConnectionStringBuilder( serverConnectionString ) { Database = name, AllowUserVariables = true }.ConnectionString;
    }

    internal sealed class Fixture( string connectionString, IAsyncDisposable server = null ) : IEphemeralFixture
    {
        public string ConnectionString { get; } = connectionString;

        public IReadOnlyDictionary<string, string> Metadata { get; } = new Dictionary<string, string>();

        public ValueTask DisposeAsync() => server?.DisposeAsync() ?? default;
    }
}
