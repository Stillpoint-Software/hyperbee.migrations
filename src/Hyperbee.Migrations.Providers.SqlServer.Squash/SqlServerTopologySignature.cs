using System.Globalization;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.SqlClient;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// SQL Server topology signature (ADR-0019): the major version, whether it is Azure SQL, and
/// the collation of the database.
/// </summary>
public sealed record SqlServerTopologySignature : ITopologySignature
{
    public const string ProviderIdValue = "sqlserver";

    public int SchemaVersion => 1;

    public string ProviderId => ProviderIdValue;

    /// <summary>16 is SQL Server 2022. Azure SQL always reports 12.</summary>
    public int MajorVersion { get; init; }

    public bool IsAzure { get; init; }

    public string Collation { get; init; } = "";

    public IReadOnlyDictionary<string, string> Properties => new Dictionary<string, string>
    {
        ["major_version"] = MajorVersion.ToString( CultureInfo.InvariantCulture ),
        ["azure"] = IsAzure ? "true" : "false",
        ["collation"] = Collation
    };

    // SQL Server 2016 has no Linux image. Azure SQL is ahead of the newest one.
    internal string DefaultImage => "mcr.microsoft.com/mssql/server:" + (IsAzure ? 17 : MajorVersion) switch
    {
        <= 14 => "2017-latest",
        15 => "2019-latest",
        16 => "2022-latest",
        _ => "2025-latest"
    };

    public bool IsCompatibleWith( ITopologySignature other, out string reason )
    {
        reason = other switch
        {
            not SqlServerTopologySignature => $"signature is `{other?.ProviderId ?? "<null>"}`, not `{ProviderIdValue}`",
            SqlServerTopologySignature signature when signature.IsAzure != IsAzure => "one is Azure SQL and the other is not",
            // An older server may not know what a newer one scripts. The reverse is safe.
            SqlServerTopologySignature signature when signature.MajorVersion < MajorVersion =>
                $"major_version is older (this={MajorVersion}, other={signature.MajorVersion})",
            SqlServerTopologySignature signature when signature.Collation != Collation =>
                $"collation differs (this={Collation}, other={signature.Collation})",
            _ => null
        };

        return reason == null;
    }

    public static async Task<SqlServerTopologySignature> CaptureAsync( SqlConnection connection, CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( connection );

        await using var command = new SqlCommand(
            "SELECT CONVERT(nvarchar(128), DATABASEPROPERTYEX(DB_NAME(), 'Collation')), CONVERT(int, SERVERPROPERTY('EngineEdition'))", connection );
        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        await reader.ReadAsync( cancellationToken ).ConfigureAwait( false );

        return new SqlServerTopologySignature
        {
            MajorVersion = int.Parse( connection.ServerVersion.Split( '.' )[0], CultureInfo.InvariantCulture ),
            Collation = reader.GetString( 0 ),
            // 5 is Azure SQL Database, 8 is Azure SQL Managed Instance.
            IsAzure = reader.GetInt32( 1 ) is 5 or 8
        };
    }
}
