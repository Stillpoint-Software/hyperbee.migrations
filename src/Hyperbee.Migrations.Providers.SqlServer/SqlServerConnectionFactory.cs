using Microsoft.Data.SqlClient;

namespace Hyperbee.Migrations.Providers.SqlServer;

/// <summary>
/// Opens connections to the migration database. The SQL Server analogue of the
/// <c>NpgsqlDataSource</c> the Postgres provider resolves from DI, which
/// <c>Microsoft.Data.SqlClient</c> has no equivalent of.
/// </summary>
/// <remarks>
/// Every caller disposes the connection it is handed. Override
/// <see cref="CreateConnection"/> to configure each connection before it opens, for
/// example to set <see cref="SqlConnection.AccessTokenCallback"/>.
/// </remarks>
public class SqlServerConnectionFactory
{
    public string ConnectionString { get; }

    public SqlServerConnectionFactory( string connectionString )
    {
        if ( string.IsNullOrWhiteSpace( connectionString ) )
            throw new ArgumentException( "A SQL Server connection string is required.", nameof( connectionString ) );

        ConnectionString = connectionString;
    }

    /// <summary>Creates a closed connection.</summary>
    protected virtual SqlConnection CreateConnection() => new( ConnectionString );

    public async Task<SqlConnection> OpenConnectionAsync( CancellationToken cancellationToken = default )
    {
        var connection = CreateConnection();

        try
        {
            await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait( false );
            throw;
        }
    }

    // Releasing the lock is synchronous, because the runner holds it as an IDisposable.
    internal SqlConnection OpenConnection()
    {
        var connection = CreateConnection();

        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
