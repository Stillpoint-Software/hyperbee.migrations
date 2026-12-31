using Hyperbee.Migrations.Squash;
using Microsoft.Data.SqlClient;
using Testcontainers.MsSql;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// Starts a SQL Server container with an empty database. The hint <c>image</c> selects the
/// version, and <c>collation</c> the collation of the database.
/// </summary>
public sealed class SqlServerEphemeralProvisioner : IEphemeralProvisioner
{
    private static readonly TimeSpan StartTimeout = TimeSpan.FromMinutes( 5 );

    public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken )
    {
        var image = hints != null && hints.TryGetValue( "image", out var value ) && !string.IsNullOrWhiteSpace( value )
            ? value
            : "mcr.microsoft.com/mssql/server:2022-latest";

        var container = new MsSqlBuilder( image )
            .WithPassword( $"aA1!{Guid.NewGuid():N}" )
            .WithCleanUp( true )
            .Build();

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

        await using var connection = new SqlConnection( serverConnectionString );
        await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );
        await using var command = new SqlCommand( $"CREATE DATABASE [{name}]{collate}", connection );
        await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );

        return new SqlConnectionStringBuilder( serverConnectionString ) { InitialCatalog = name }.ConnectionString;
    }

    internal sealed class Fixture( string connectionString, IAsyncDisposable server = null ) : IEphemeralFixture
    {
        public string ConnectionString { get; } = connectionString;

        public IReadOnlyDictionary<string, string> Metadata { get; } = new Dictionary<string, string>();

        public ValueTask DisposeAsync() => server?.DisposeAsync() ?? default;
    }
}
