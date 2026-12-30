using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;
using MySqlConnector;

namespace Hyperbee.Migrations.Providers.MySql.Squash;

/// <summary>
/// MySQL topology signature (ADR-0019): MySQL or MariaDB, the version, and the collation of
/// the database.
/// </summary>
/// <param name="Engine"><c>mysql</c> or <c>mariadb</c>, which is also the name of its image.</param>
/// <param name="Version">The first two parts, such as 8.4.</param>
/// <param name="Collation">The collation of the database.</param>
public sealed record MySqlTopologySignature( string Engine, Version Version, string Collation ) : ITopologySignature
{
    public const string ProviderIdValue = "mysql";

    public int SchemaVersion => 1;

    public string ProviderId => ProviderIdValue;

    public IReadOnlyDictionary<string, string> Properties => new Dictionary<string, string>
    {
        ["engine"] = Engine,
        ["version"] = Version.ToString(),
        ["collation"] = Collation
    };

    internal string DefaultImage => $"{Engine}:{Version}";

    public bool IsCompatibleWith( ITopologySignature other, out string reason )
    {
        reason = other switch
        {
            not MySqlTopologySignature => $"signature is `{other?.ProviderId ?? "<null>"}`, not `{ProviderIdValue}`",
            MySqlTopologySignature signature when signature.Engine != Engine =>
                $"engine differs (this={Engine}, other={signature.Engine})",
            // An older server may not know what a newer one scripts. The reverse is safe.
            MySqlTopologySignature signature when signature.Version < Version =>
                $"version is older (this={Version}, other={signature.Version})",
            MySqlTopologySignature signature when signature.Collation != Collation =>
                $"collation differs (this={Collation}, other={signature.Collation})",
            _ => null
        };

        return reason == null;
    }

    public static async Task<MySqlTopologySignature> CaptureAsync( MySqlConnection connection, CancellationToken cancellationToken = default )
    {
        await using var command = new MySqlCommand( "SELECT VERSION(), @@collation_database", connection );
        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        await reader.ReadAsync( cancellationToken ).ConfigureAwait( false );

        var version = reader.GetString( 0 );

        return new MySqlTopologySignature(
            version.IndexOf( "MariaDB", StringComparison.OrdinalIgnoreCase ) >= 0 ? "mariadb" : "mysql",
            Version.Parse( Regex.Match( version, @"^\d+\.\d+" ).Value ),
            reader.GetString( 1 ) );
    }
}
