using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Providers.Sqlite;

/// <summary>
/// Opens connections to the migration database. The SQLite analogue of the
/// <c>NpgsqlDataSource</c> the Postgres provider resolves from DI.
/// </summary>
/// <remarks>
/// <para>
/// <c>Microsoft.Data.Sqlite</c> has no data-source type and no
/// <c>AddSqliteDataSource</c>, so unlike Npgsql, MongoDB, Couchbase and Aerospike
/// there is no consumer-registered client for this provider to pick up. The
/// library therefore supplies the factory, the way it supplies the OpenSearch
/// client (ADR-0030), and keeps the concrete-driver shape the other relational
/// provider uses rather than taking an open-connection delegate over
/// <c>System.Data.Common</c>.
/// </para>
/// <para>
/// Every caller disposes the connection it is handed; the underlying
/// <c>Microsoft.Data.Sqlite</c> connection pool keeps the handle warm. Override
/// <see cref="OpenConnectionAsync"/> to apply connection-scoped pragmas
/// (<c>journal_mode</c>, <c>busy_timeout</c>, <c>foreign_keys</c>) on every
/// connection this provider opens.
/// </para>
/// <para>
/// A bare <c>Data Source=:memory:</c> connection string does not work: each
/// connection gets a private, empty database, so the ledger vanishes between
/// commands. For an in-memory database use a shared cache
/// (<c>Data Source=file:name?mode=memory&amp;cache=shared</c>) and hold one
/// connection open for the lifetime of the run, or point the connection string at
/// a file.
/// </para>
/// </remarks>
public class SqliteConnectionFactory
{
    public string ConnectionString { get; }

    public SqliteConnectionFactory( string connectionString )
    {
        if ( string.IsNullOrWhiteSpace( connectionString ) )
            throw new ArgumentException( "A SQLite connection string is required.", nameof( connectionString ) );

        ConnectionString = connectionString;
    }

    public virtual async Task<SqliteConnection> OpenConnectionAsync( CancellationToken cancellationToken = default )
    {
        var connection = new SqliteConnection( ConnectionString );

        try
        {
            await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait( false );
            throw;
        }

        return connection;
    }
}
