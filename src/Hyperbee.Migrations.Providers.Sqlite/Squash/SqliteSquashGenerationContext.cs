using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// SQLite-specific squash generation context: the operator's live database, used only to
/// capture the topology, plus an injected way to capture a snapshot of a scratch one.
/// </summary>
public sealed class SqliteSquashGenerationContext : ISquashGenerationContext
{
    public string ProviderId => SqliteTopologySignature.ProviderIdValue;
    public string SquashName { get; }
    public long SquashVersion { get; }

    /// <summary>Opens the operator's ledger database.</summary>
    public SqliteConnectionFactory ConnectionFactory { get; }

    /// <summary>
    /// Applies the migrations through a version to an empty database and reads the
    /// resulting schema. Callers inject it; <c>SqliteSquashProvider</c> uses a temp file.
    /// </summary>
    public Func<SnapshotCaptureRequest, CancellationToken, Task<SqliteSchemaSnapshot>> CaptureSnapshotAsync { get; }

    public SqliteSquashGenerationContext(
        string squashName,
        long squashVersion,
        SqliteConnectionFactory connectionFactory,
        Func<SnapshotCaptureRequest, CancellationToken, Task<SqliteSchemaSnapshot>> captureSnapshotAsync )
    {
        if ( string.IsNullOrWhiteSpace( squashName ) )
            throw new ArgumentException( "squashName is required.", nameof( squashName ) );
        if ( squashVersion <= 0 )
            throw new ArgumentException( "squashVersion must be positive.", nameof( squashVersion ) );

        SquashName = squashName;
        SquashVersion = squashVersion;
        ConnectionFactory = connectionFactory ?? throw new ArgumentNullException( nameof( connectionFactory ) );
        CaptureSnapshotAsync = captureSnapshotAsync ?? throw new ArgumentNullException( nameof( captureSnapshotAsync ) );
    }
}

/// <summary>Inputs for a single snapshot capture round.</summary>
/// <param name="Label">Names the round in error messages.</param>
/// <param name="UpToVersion">Apply migrations with Version &lt;= this value.</param>
public sealed record SnapshotCaptureRequest( string Label, long UpToVersion );
