using System.Data.Common;
using Cassandra;

namespace Hyperbee.Migrations.Providers.Cassandra;

/// <summary>
/// Creates a cluster from a connection string, for tools that take one: the standalone runner
/// and the squash CLI. An application can register any <see cref="ISession"/>.
/// </summary>
/// <remarks>
/// The keys are those of the driver's <see cref="CassandraConnectionStringBuilder"/>, such as
/// <c>Contact Points</c>, <c>Port</c>, <c>Username</c> and <c>Password</c>, and also
/// <c>Ssl</c>, which the driver has no key for.
/// </remarks>
public static class CassandraClusterFactory
{
    private const string Ssl = "Ssl";

    private static readonly string[] Keys = ["Contact Points", "Port", "Username", "Password", "Default Keyspace", "Cluster Name", Ssl];

    public static Cluster Create( string connectionString )
    {
        var values = new DbConnectionStringBuilder { ConnectionString = connectionString ?? "" };
        // The driver ignores a key that it does not know.
        foreach ( string key in values.Keys )
        {
            if ( !Keys.Contains( key, StringComparer.OrdinalIgnoreCase ) )
                throw new ArgumentException( $"Unknown key `{key}` in the Cassandra connection string. Use {string.Join( ", ", Keys )}.", nameof( connectionString ) );
        }

        var ssl = values.TryGetValue( Ssl, out var value ) && bool.Parse( (string) value );
        values.Remove( Ssl );

        var builder = Cluster.Builder().WithConnectionString( values.ConnectionString );

        return (ssl ? builder.WithSSL() : builder).Build();
    }
}
