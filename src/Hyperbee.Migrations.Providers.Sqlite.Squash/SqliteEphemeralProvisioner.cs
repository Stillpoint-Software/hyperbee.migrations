using Hyperbee.Migrations.Squash;
using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// Default SQLite <see cref="IEphemeralProvisioner"/>. SQLite runs inside the process, so
/// the scratch database is a temp file rather than a container.
/// </summary>
public sealed class SqliteEphemeralProvisioner : IEphemeralProvisioner
{
    public Task<IEphemeralFixture> ProvisionAsync(
        IReadOnlyDictionary<string, string> hints,
        CancellationToken cancellationToken )
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IEphemeralFixture>( new SqliteEphemeralFixture() );
    }
}

/// <summary>
/// An empty database in a temp directory of its own. Disposal deletes the directory, and
/// with it the <c>-wal</c>, <c>-shm</c> and <c>-journal</c> files SQLite may leave beside
/// the database.
/// </summary>
public sealed class SqliteEphemeralFixture : IEphemeralFixture
{
    private readonly string _directory;

    public string ConnectionString { get; }
    public IReadOnlyDictionary<string, string> Metadata { get; }

    internal SqliteEphemeralFixture()
    {
        _directory = Path.Combine( Path.GetTempPath(), "hyperbee-squash-" + Guid.NewGuid().ToString( "N" ) );
        Directory.CreateDirectory( _directory );

        var path = Path.Combine( _directory, "scratch.db" );

        // A pooled connection keeps the file open after it is closed, and Windows will not
        // delete an open file.
        ConnectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        Metadata = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase ) { ["path"] = path };
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            Directory.Delete( _directory, recursive: true );
        }
        catch ( Exception ex ) when ( ex is IOException or UnauthorizedAccessException )
        {
            // The migration host still holds the file. Leaving it to the temp cleaner is
            // better than failing a squash that has already succeeded.
        }

        return default;
    }
}
