using System.Globalization;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// SQLite topology signature per ADR-0019 + A14.
/// </summary>
/// <remarks>
/// <para>
/// SQLite has no server, so the version here is that of the library linked into the
/// process that captured the signature, not a property of the database file. The text
/// encoding is a property of the file and is fixed when the file is created.
/// </para>
/// <para>
/// <see cref="IsCompatibleWith"/> rules: the major version and the encoding must match,
/// and the other library must not be older than this one. A definition written for a newer
/// SQLite can use syntax an older one cannot parse (<c>STRICT</c> needs 3.37,
/// <c>GENERATED</c> columns need 3.31); the reverse is safe.
/// </para>
/// </remarks>
public sealed record SqliteTopologySignature : ITopologySignature
{
    public const string ProviderIdValue = "sqlite";

    public int SchemaVersion => 1;
    public string ProviderId => ProviderIdValue;

    public int LibraryMajor { get; init; }
    public int LibraryMinor { get; init; }
    public string Encoding { get; init; } = "";

    public IReadOnlyDictionary<string, string> Properties => new Dictionary<string, string>
    {
        ["library_major"] = LibraryMajor.ToString( CultureInfo.InvariantCulture ),
        ["library_minor"] = LibraryMinor.ToString( CultureInfo.InvariantCulture ),
        ["encoding"] = Encoding
    };

    public bool IsCompatibleWith( ITopologySignature other, out string reason )
    {
        if ( other is not SqliteTopologySignature sqlite )
        {
            reason = $"signature is `{other?.ProviderId ?? "<null>"}`, not `{ProviderIdValue}`";
            return false;
        }

        if ( sqlite.LibraryMajor != LibraryMajor )
        {
            reason = $"library_major differs (this={LibraryMajor}, other={sqlite.LibraryMajor})";
            return false;
        }

        if ( sqlite.LibraryMinor < LibraryMinor )
        {
            reason = $"library_minor is older (this={LibraryMinor}, other={sqlite.LibraryMinor})";
            return false;
        }

        if ( !string.Equals( sqlite.Encoding, Encoding, StringComparison.Ordinal ) )
        {
            reason = $"encoding differs (this='{Encoding}', other='{sqlite.Encoding}')";
            return false;
        }

        reason = null;
        return true;
    }

    public static async Task<SqliteTopologySignature> CaptureAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( connection );

        // e.g. 3.53.4
        var version = Version.Parse( connection.ServerVersion );

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA encoding";
        var encoding = await command.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false );

        return new SqliteTopologySignature
        {
            LibraryMajor = version.Major,
            LibraryMinor = version.Minor,
            Encoding = (string) encoding
        };
    }
}
