using Hyperbee.Migrations.Providers.Sqlite;
using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Tests.Providers.Sqlite;

// A throwaway database file plus the factory that opens it.
//
// Tier placement: these tests drive the real engine, real driver and real SQL, with
// no network and no container -- a shape ADR-0031's three tiers do not name, because
// every provider it was written against needs a server. The nearest tier is Tier 2
// (wire): real client, real statements, nothing faked but the deployment. They run in
// the unit project and on every Tier 1 framework. The one divergence from Tier 1's
// "no I/O of any kind" is a temp file, which is deliberate -- an embedded database IS
// the deployment, so faking it away would test nothing.
internal sealed class SqliteTempDatabase : IDisposable
{
    public string Path { get; }
    public SqliteConnectionFactory Factory { get; }

    public SqliteTempDatabase()
    {
        Path = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            $"hyperbee-migrations-{Guid.NewGuid():N}.db" );

        Factory = new SqliteConnectionFactory( $"Data Source={Path}" );
    }

    public SqliteConnection Open()
    {
        var connection = new SqliteConnection( Factory.ConnectionString );
        connection.Open();
        return connection;
    }

    public long ScalarCount( string sql )
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64( command.ExecuteScalar() );
    }

    public void Dispose()
    {
        // Microsoft.Data.Sqlite pools connections, and Windows will not delete a file
        // a pooled handle still holds open.
        SqliteConnection.ClearAllPools();

        try
        {
            File.Delete( Path );
        }
        catch ( IOException )
        {
            // A leaked handle is not a test failure; the temp directory is swept anyway.
        }
    }
}
