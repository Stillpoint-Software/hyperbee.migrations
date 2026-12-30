using System.Globalization;
using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Sqlite;

internal class SqliteRecordStore : IMigrationRecordStore, ITransactionalRecordStore
{
    // SQLite's compiled-in parameter ceiling is 32766 on the SQLitePCLRaw bundles this
    // package depends on, and 999 on builds older than SQLite 3.32. Candidate-id and
    // version lists are chunked well under the older floor so the predicate stays a
    // parameterized IN list on every build, instead of needing json_each (which would
    // make the provider depend on the JSON extension being compiled in).
    private const int MaxParametersPerBatch = 500;

    private readonly SqliteConnectionFactory _connectionFactory;
    private readonly SqliteMigrationOptions _options;
    private readonly ILogger<SqliteRecordStore> _logger;
    private volatile string _lockOwner;

    public SqliteRecordStore(
        SqliteConnectionFactory connectionFactory,
        SqliteMigrationOptions options,
        ILogger<SqliteRecordStore> logger )
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException( nameof( connectionFactory ) );
        _options = options ?? throw new ArgumentNullException( nameof( options ) );
        _logger = logger;

        // Table names are interpolated into DDL and DML: SQLite binds values, never
        // identifiers. Reject anything that is not a plain identifier at construction
        // so a configuration mistake fails at startup rather than as broken SQL.
        MigrationTableName = Identifier( _options.TableName, nameof( SqliteMigrationOptions.TableName ) );
        ReplacesTableName = Identifier( _options.ReplacesName, nameof( SqliteMigrationOptions.ReplacesName ) );
        LockTableName = Identifier( _options.LockName, nameof( SqliteMigrationOptions.LockName ) );
    }

    private string MigrationTableName { get; }
    private string ReplacesTableName { get; }
    private string LockTableName { get; }

    private static string Identifier( string value, string optionName )
    {
        if ( string.IsNullOrWhiteSpace( value ) )
            throw new ArgumentException( $"{optionName} is required.", nameof( value ) );

        foreach ( var c in value )
        {
            if ( !char.IsLetterOrDigit( c ) && c != '_' )
                throw new ArgumentException(
                    $"{optionName} '{value}' is not a valid SQLite table name: use letters, digits and underscores only.",
                    nameof( value ) );
        }

        return value;
    }

    // ---- ledger sessions --------------------------------------------------

    // Every ledger statement runs through a session so that it enrolls in the
    // ambient Tier-2 transaction when one is active (ADR-0028). Reading the ledger
    // on a second connection while the ambient transaction holds SQLite's write
    // lock would either miss that transaction's own uncommitted rows or block on
    // SQLITE_BUSY, so the ambient connection is used for reads as well as writes.
    private sealed class LedgerSession : IAsyncDisposable
    {
        private readonly bool _owned;
        private SqliteTransaction _localTransaction;

        public SqliteConnection Connection { get; }
        public SqliteTransaction Transaction => _localTransaction ?? Ambient?.Transaction;
        private SqliteMigrationTransaction Ambient { get; }

        private LedgerSession( SqliteConnection connection, bool owned, SqliteMigrationTransaction ambient )
        {
            Connection = connection;
            _owned = owned;
            Ambient = ambient;
        }

        public static async Task<LedgerSession> OpenAsync(
            SqliteConnectionFactory factory,
            bool transactional,
            CancellationToken cancellationToken )
        {
            if ( MigrationContext.Current?.AmbientTransaction is SqliteMigrationTransaction ambient )
            {
                // Already inside a transaction that spans body + journal write; do not
                // nest one (SQLite has savepoints, not nested transactions) and do not
                // own the connection.
                return new LedgerSession( ambient.Connection, owned: false, ambient );
            }

            var connection = await factory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
            var session = new LedgerSession( connection, owned: true, null );

            if ( transactional )
            {
                try
                {
                    session._localTransaction = (SqliteTransaction) await connection
                        .BeginTransactionAsync( cancellationToken ).ConfigureAwait( false );
                }
                catch
                {
                    await connection.DisposeAsync().ConfigureAwait( false );
                    throw;
                }
            }

            return session;
        }

        public SqliteCommand CreateCommand( string sql )
        {
            var command = Connection.CreateCommand();
            command.CommandText = sql;
            command.Transaction = Transaction;
            return command;
        }

        // Commits only a transaction this session started. An ambient Tier-2
        // transaction is the runner's to commit.
        public async Task CompleteAsync()
        {
            if ( _localTransaction != null )
                await _localTransaction.CommitAsync().ConfigureAwait( false );
        }

        public async ValueTask DisposeAsync()
        {
            if ( _localTransaction != null )
                await _localTransaction.DisposeAsync().ConfigureAwait( false );

            if ( _owned )
                await Connection.DisposeAsync().ConfigureAwait( false );
        }
    }

    // ---- IMigrationRecordStore --------------------------------------------

    public async Task InitializeAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( InitializeAsync ) );

        await using var connection = await _connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        await using ( var createCommand = connection.CreateCommand() )
        {
            createCommand.CommandText = CreateMigrationTable();
            await createCommand.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }

        // SQLite has no ADD COLUMN IF NOT EXISTS, so each column is gated on
        // PRAGMA table_info. The CREATE above already declares all four columns, so
        // this only fires against a ledger table someone else created -- which is the
        // adoption path this provider exists for: a hand-written SQLite runner whose
        // table has record_id and run_on but no checksum or kind.
        var columns = await ReadColumnNamesAsync( connection, MigrationTableName, cancellationToken ).ConfigureAwait( false );

        if ( !columns.Contains( "checksum" ) )
            await ExecuteAsync( connection, $"ALTER TABLE \"{MigrationTableName}\" ADD COLUMN checksum TEXT NULL", cancellationToken ).ConfigureAwait( false );

        if ( !columns.Contains( "kind" ) )
        {
            // SQLite cannot add a CHECK constraint to an existing table without
            // rebuilding it, so an adopted table gets the column without the kind
            // domain check. The library validates Kind/Replaces consistency in
            // MigrationRecord.EnsureLedgerIntegrity on every read and write, so the
            // invariant is still enforced -- just in the library rather than the file.
            await ExecuteAsync( connection, $"ALTER TABLE \"{MigrationTableName}\" ADD COLUMN kind INTEGER NOT NULL DEFAULT 0", cancellationToken ).ConfigureAwait( false );
        }
    }

    public async Task<IDisposable> CreateLockAsync()
    {
        _logger.LogDebug( "Running {action}", nameof( CreateLockAsync ) );

        // Each acquisition carries its own token. Release is scoped to that token, so a
        // runner that outlived its own lock cannot delete the row its successor took
        // over. The row is pinned to id 1, so the token is what distinguishes holders.
        var owner = Guid.NewGuid().ToString( "N" );

        // A diagnostic read, kept only to preserve the log messages the other providers
        // emit. It is deliberately NOT a guard: by the time the acquire below runs,
        // another runner may have taken the row over, and the acquire's own WHERE
        // clause is what decides the outcome. A stale read can therefore only make the
        // log text stale, never let two runners hold the lock.
        await using ( var connection = await _connectionFactory.OpenConnectionAsync().ConfigureAwait( false ) )
        {
            await using var getLockCommand = connection.CreateCommand();
            getLockCommand.CommandText = GetMigrationLock();
            var migrationLock = await getLockCommand.ExecuteScalarAsync().ConfigureAwait( false );

            if ( migrationLock is string releaseOnText )
            {
                var releaseOn = ParseTimestamp( releaseOnText );

                _logger.LogWarning( "{action} Lock already exists", nameof( CreateLockAsync ) );

                if ( releaseOn < DateTimeOffset.UtcNow )
                    _logger.LogInformation( "{action} Lock expired on {releaseOn}", nameof( CreateLockAsync ), releaseOn );
            }
        }

        int rows;

        try
        {
            await using var connection = await _connectionFactory.OpenConnectionAsync().ConfigureAwait( false );
            await using var command = connection.CreateCommand();

            // Acquisition is one statement, so the read of release_on and the write that
            // depends on it cannot interleave with another runner. The row is inserted
            // when the table is empty, and taken over only when the stored release_on is
            // already in the past. A live lock matches neither branch and reports zero
            // rows affected.
            command.CommandText = InsertMigrationLock();

            var now = DateTimeOffset.UtcNow;
            command.Parameters.AddWithValue( "@owner", owner );
            command.Parameters.AddWithValue( "@lockedOn", FormatTimestamp( now ) );
            command.Parameters.AddWithValue( "@releaseOn", FormatTimestamp( now + _options.LockMaxLifetime ) );
            command.Parameters.AddWithValue( "@now", FormatTimestamp( now ) );

            rows = await command.ExecuteNonQueryAsync().ConfigureAwait( false );
        }
        catch ( Exception ex )
        {
            // A genuine database error still surfaces the way it did before: wrapped,
            // with the driver exception as the inner exception.
            _logger.LogError( ex, "{action} unable to create database lock", nameof( CreateLockAsync ) );
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable.", ex );
        }

        if ( rows == 0 )
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable." );

        _lockOwner = owner;
        return new RenewingLock( _options.LockMaxLifetime, RenewAsync, Release, _logger );

        async Task<bool> RenewAsync( CancellationToken cancellationToken )
        {
            await using var connection = await _connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
            await using var command = connection.CreateCommand();
            return await RenewMigrationLockAsync( command, owner, cancellationToken ).ConfigureAwait( false );
        }

        void Release()
        {
            _lockOwner = null;
            _logger.LogInformation( "{action} disposing lock", nameof( CreateLockAsync ) );

            try
            {
                using var connection = OpenConnectionForRelease();
                using var command = connection.CreateCommand();
                command.CommandText = DeleteMigrationLock();
                command.Parameters.AddWithValue( "@owner", owner );
                command.ExecuteNonQuery();
            }
            catch ( Exception ex )
            {
                _logger.LogCritical( ex, "{action} unable to remove database lock", nameof( CreateLockAsync ) );
                throw;
            }
        }
    }

    private async Task<bool> RenewMigrationLockAsync( SqliteCommand command, string owner, CancellationToken cancellationToken )
    {
        command.CommandText = $"UPDATE \"{LockTableName}\" SET release_on = @releaseOn WHERE id = 1 AND owner = @owner";
        command.Parameters.AddWithValue( "@releaseOn", FormatTimestamp( DateTimeOffset.UtcNow + _options.LockMaxLifetime ) );
        command.Parameters.AddWithValue( "@owner", owner );
        return await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false ) == 1;
    }

    // IDisposable is synchronous and SqliteConnectionFactory only opens
    // asynchronously, so the release path has to block on the async open. It must go
    // through the factory: a consumer's override is where connection-scoped pragmas
    // (busy_timeout, an encryption key) are applied, and a release that opened its own
    // SqliteConnection would silently skip them. Task.Run runs the await on the thread
    // pool, where SynchronizationContext.Current is null, so a UI or legacy ASP.NET
    // context cannot deadlock on the continuation.
    private SqliteConnection OpenConnectionForRelease() =>
        Task.Run( () => _connectionFactory.OpenConnectionAsync( CancellationToken.None ) )
            .GetAwaiter()
            .GetResult();

    public async Task<bool> ExistsAsync( string recordId )
    {
        if ( recordId == null )
            throw new ArgumentNullException( nameof( recordId ) );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ExistsAsync ), recordId );

        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: false, CancellationToken.None ).ConfigureAwait( false );
        await using var command = session.CreateCommand( $"SELECT record_id FROM \"{MigrationTableName}\" WHERE record_id = @id" );
        command.Parameters.AddWithValue( "@id", recordId );

        var id = await command.ExecuteScalarAsync().ConfigureAwait( false );

        _logger.LogDebug( "{action} found `{recordId}`", nameof( ExistsAsync ), id );

        return id != null;
    }

    public async Task<MigrationRecord> ReadAsync( string recordId )
    {
        if ( recordId == null )
            throw new ArgumentNullException( nameof( recordId ) );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ReadAsync ), recordId );

        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: false, CancellationToken.None ).ConfigureAwait( false );
        return await ReadAsync( session, recordId, CancellationToken.None ).ConfigureAwait( false );
    }

    private async Task<MigrationRecord> ReadAsync( LedgerSession session, string recordId, CancellationToken cancellationToken )
    {
        string id;
        DateTimeOffset runOn;
        string checksum;
        MigrationRecordKind kind;

        await using ( var command = session.CreateCommand(
            $"SELECT record_id, run_on, checksum, kind FROM \"{MigrationTableName}\" WHERE record_id = @id" ) )
        {
            command.Parameters.AddWithValue( "@id", recordId );

            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );

            if ( !await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                return null;

            id = reader.GetString( 0 );
            runOn = ParseTimestamp( reader.GetString( 1 ) );
            // checksum (NULL on pre-checksum-era rows), kind (defaults to 0 = Migration)
            checksum = reader.IsDBNull( 2 ) ? null : reader.GetString( 2 );
            kind = (MigrationRecordKind) reader.GetInt32( 3 );
        }

        var replaces = await ReadReplacesAsync( session, recordId, cancellationToken ).ConfigureAwait( false );

        var record = new MigrationRecord
        {
            Id = id,
            RunOn = runOn,
            Checksum = checksum,
            Kind = kind,
            Replaces = replaces
        };

        record.EnsureLedgerIntegrity();
        return record;
    }

    private async Task<long[]> ReadReplacesAsync( LedgerSession session, string recordId, CancellationToken cancellationToken )
    {
        await using var command = session.CreateCommand(
            $"SELECT version FROM \"{ReplacesTableName}\" WHERE record_id = @id ORDER BY version" );
        command.Parameters.AddWithValue( "@id", recordId );

        var versions = new List<long>();

        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            versions.Add( reader.GetInt64( 0 ) );

        return versions.Count == 0 ? Array.Empty<long>() : versions.ToArray();
    }

    public async Task DeleteAsync( string recordId )
    {
        if ( recordId == null )
            throw new ArgumentNullException( nameof( recordId ) );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( DeleteAsync ), recordId );

        // Child rows go first and in the same transaction: the replaces table carries
        // no foreign key, because enforcing one would require PRAGMA foreign_keys=ON
        // on every connection the provider opens, which would also change the
        // behavior of a consumer's own migration bodies.
        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: true, CancellationToken.None ).ConfigureAwait( false );

        await using ( var command = session.CreateCommand( $"DELETE FROM \"{ReplacesTableName}\" WHERE record_id = @id" ) )
        {
            command.Parameters.AddWithValue( "@id", recordId );
            await command.ExecuteNonQueryAsync().ConfigureAwait( false );
        }

        await using ( var command = session.CreateCommand( $"DELETE FROM \"{MigrationTableName}\" WHERE record_id = @id" ) )
        {
            command.Parameters.AddWithValue( "@id", recordId );
            await command.ExecuteNonQueryAsync().ConfigureAwait( false );
        }

        await session.CompleteAsync().ConfigureAwait( false );
    }

    public async Task WriteAsync( string recordId )
    {
        if ( recordId == null )
            throw new ArgumentNullException( nameof( recordId ) );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( WriteAsync ), recordId );

        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: false, CancellationToken.None ).ConfigureAwait( false );
        await using var command = session.CreateCommand(
            $"INSERT INTO \"{MigrationTableName}\" (record_id, run_on, kind) VALUES (@id, @runOn, 0)" );

        command.Parameters.AddWithValue( "@id", recordId );
        command.Parameters.AddWithValue( "@runOn", FormatTimestamp( DateTimeOffset.UtcNow ) );

        await command.ExecuteNonQueryAsync().ConfigureAwait( false );
    }

    public async Task<WriteOutcome> WriteAsync(
        MigrationRecord record,
        WritePrecondition precondition = WritePrecondition.None,
        CancellationToken cancellationToken = default )
    {
        if ( record == null )
            throw new ArgumentNullException( nameof( record ) );

        record.EnsureLedgerIntegrity();

        _logger.LogDebug( "Running {action} (record-bearing) with `{recordId}` precondition={precondition}",
            nameof( WriteAsync ), record.Id, precondition );

        // MustNotExist: INSERT ... ON CONFLICT DO NOTHING; check rows-affected.
        // None: UPSERT. Both are SQLite 3.24+, which every supported bundle exceeds.
        // The ledger row and its replaces child rows must land together, so the write
        // runs in one transaction -- the ambient Tier-2 one when the runner published
        // it, otherwise a local one.
        var sql = precondition == WritePrecondition.MustNotExist
            ? $"INSERT INTO \"{MigrationTableName}\" (record_id, run_on, checksum, kind) " +
              "VALUES (@id, @runOn, @checksum, @kind) ON CONFLICT (record_id) DO NOTHING"
            : $"INSERT INTO \"{MigrationTableName}\" (record_id, run_on, checksum, kind) " +
              "VALUES (@id, @runOn, @checksum, @kind) " +
              "ON CONFLICT (record_id) DO UPDATE SET run_on = excluded.run_on, checksum = excluded.checksum, kind = excluded.kind";

        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: true, cancellationToken ).ConfigureAwait( false );

        int rows;

        await using ( var command = session.CreateCommand( sql ) )
        {
            command.Parameters.AddWithValue( "@id", record.Id );
            command.Parameters.AddWithValue( "@runOn", FormatTimestamp( record.RunOn ) );
            command.Parameters.AddWithValue( "@checksum", (object) record.Checksum ?? DBNull.Value );
            command.Parameters.AddWithValue( "@kind", (int) record.Kind );

            rows = await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }

        if ( precondition == WritePrecondition.None || rows == 1 )
        {
            await WriteReplacesAsync( session, record, cancellationToken ).ConfigureAwait( false );

            // SQLite allows one writer, so the lock cannot be renewed while a migration's
            // transaction is open. Renewing it in that transaction means that the commit
            // never exposes an expired lock to a waiting runner.
            if ( _lockOwner is { } owner )
            {
                await using var renew = session.CreateCommand( string.Empty );
                await RenewMigrationLockAsync( renew, owner, cancellationToken ).ConfigureAwait( false );
            }

            await session.CompleteAsync().ConfigureAwait( false );
            return WriteOutcome.Created;
        }

        // MustNotExist + rows == 0: row already exists; compare checksums to decide.
        // Read on the same session, so a row written earlier in the ambient
        // transaction is visible and a second connection cannot block on the write lock.
        var existing = await ReadAsync( session, record.Id, cancellationToken ).ConfigureAwait( false );
        await session.CompleteAsync().ConfigureAwait( false );

        if ( existing != null && string.Equals( existing.Checksum, record.Checksum, StringComparison.Ordinal ) )
            return WriteOutcome.AlreadyExistsBenign;

        return WriteOutcome.PreconditionFailed;
    }

    // Replaces has no array column to overwrite, so the upsert path clears the
    // record's stale child rows before inserting the current set. On the
    // MustNotExist path the parent row was absent, so there is nothing to clear --
    // except after a DeleteAsync/WriteAsync cycle on a store an older version wrote,
    // so the delete runs on both paths and costs one indexed statement.
    private async Task WriteReplacesAsync( LedgerSession session, MigrationRecord record, CancellationToken cancellationToken )
    {
        await using ( var command = session.CreateCommand( $"DELETE FROM \"{ReplacesTableName}\" WHERE record_id = @id" ) )
        {
            command.Parameters.AddWithValue( "@id", record.Id );
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }

        var replaces = record.Replaces;
        if ( replaces == null || replaces.Length == 0 )
            return;

        await using var insert = session.CreateCommand(
            $"INSERT INTO \"{ReplacesTableName}\" (record_id, version) VALUES (@id, @version) ON CONFLICT (record_id, version) DO NOTHING" );

        insert.Parameters.AddWithValue( "@id", record.Id );
        var versionParameter = insert.Parameters.Add( "@version", SqliteType.Integer );

        foreach ( var version in replaces )
        {
            versionParameter.Value = version;
            await insert.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }
    }

    public async Task<ReadOnlyIdSet> IntersectWithAppliedAsync(
        IEnumerable<string> candidateIds,
        CancellationToken cancellationToken = default )
    {
        if ( candidateIds == null )
            throw new ArgumentNullException( nameof( candidateIds ) );

        var ids = candidateIds as string[] ?? candidateIds.ToArray();
        var found = new HashSet<string>( StringComparer.Ordinal );
        if ( ids.Length == 0 )
            return found;

        // CONTRACT (ADR-0027): kind-agnostic existence by id. There is no
        // `kind = 0` predicate here on purpose -- the interruption-safety pre-scan
        // reuses this method to find InProgress sentinel rows by their derived ids,
        // so filtering by kind would silently stop detecting interrupted migrations.
        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: false, cancellationToken ).ConfigureAwait( false );

        foreach ( var batch in Batch( ids, MaxParametersPerBatch ) )
        {
            await using var command = session.CreateCommand(
                $"SELECT record_id FROM \"{MigrationTableName}\" WHERE record_id IN ({Placeholders( batch.Count )})" );

            for ( var i = 0; i < batch.Count; i++ )
                command.Parameters.AddWithValue( "@p" + i.ToString( CultureInfo.InvariantCulture ), batch[i] );

            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
            while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                found.Add( reader.GetString( 0 ) );
        }

        return found;
    }

    public async Task<ReadOnlyIdSet> ReadRecordIdsAsync( CancellationToken cancellationToken = default )
    {
        var ids = new HashSet<string>( StringComparer.Ordinal );
        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: false, cancellationToken ).ConfigureAwait( false );
        await using var command = session.CreateCommand( $"SELECT record_id FROM \"{MigrationTableName}\"" );

        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            ids.Add( reader.GetString( 0 ) );

        return ids;
    }

    public async Task<ReadOnlyVersionSet> IntersectWithSquashedAsync(
        IEnumerable<long> versions,
        CancellationToken cancellationToken = default )
    {
        if ( versions == null )
            throw new ArgumentNullException( nameof( versions ) );

        var inputs = versions as long[] ?? versions.ToArray();
        var covered = new HashSet<long>();
        if ( inputs.Length == 0 )
            return covered;

        // Transitive squash satisfaction (ADR-0019 A6): a Squash row whose replaces
        // set contains v means v is satisfied even though no direct Migration_<v> row
        // exists. SQLite has no array type and no array-overlap operator, so replaces
        // is a child table and the query is a join: the index on (version) seeks the
        // candidate child rows and the ledger primary key resolves each parent's kind.
        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: false, cancellationToken ).ConfigureAwait( false );

        foreach ( var batch in Batch( inputs, MaxParametersPerBatch ) )
        {
            await using var command = session.CreateCommand(
                $"SELECT DISTINCT r.version FROM \"{ReplacesTableName}\" r " +
                $"JOIN \"{MigrationTableName}\" l ON l.record_id = r.record_id " +
                $"WHERE l.kind = {(int) MigrationRecordKind.Squash} AND r.version IN ({Placeholders( batch.Count )})" );

            for ( var i = 0; i < batch.Count; i++ )
                command.Parameters.AddWithValue( "@p" + i.ToString( CultureInfo.InvariantCulture ), batch[i] );

            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
            while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                covered.Add( reader.GetInt64( 0 ) );
        }

        return covered;
    }

    // ---- ITransactionalRecordStore ----------------------------------------

    // ADR-0028: begin a Tier-2 transaction spanning the migration body + journal
    // write. SQLite is transactional for DDL and DML alike, so this is always
    // available. The migration lock and InitializeAsync run on their own
    // connections outside this scope, which is intended.
    public async Task<IMigrationTransactionScope> BeginTransactionAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( BeginTransactionAsync ) );
        return await SqliteMigrationTransaction.CreateAsync( _connectionFactory, cancellationToken ).ConfigureAwait( false );
    }

    // ---- SQL --------------------------------------------------------------

    // Idempotent. The kind CHECK carries the full domain from the start
    // (0=Migration, 1=Squash, 2=Baseline, 3=Recovery, 4=InProgress): this provider
    // has no deployments that predate any of those values, so there is no widening
    // step -- which matters, because SQLite cannot alter a CHECK without rebuilding
    // the table.
    private string CreateMigrationTable() =>
        $"""
         CREATE TABLE IF NOT EXISTS "{MigrationTableName}"
         (
             record_id  TEXT NOT NULL PRIMARY KEY,
             run_on     TEXT NOT NULL,
             checksum   TEXT NULL,
             kind       INTEGER NOT NULL DEFAULT 0 CHECK (kind IN (0, 1, 2, 3, 4))
         );

         CREATE TABLE IF NOT EXISTS "{ReplacesTableName}"
         (
             record_id  TEXT NOT NULL,
             version    INTEGER NOT NULL,
             PRIMARY KEY (record_id, version)
         );

         CREATE INDEX IF NOT EXISTS "ix_{ReplacesTableName}_version" ON "{ReplacesTableName}" (version);

         CREATE TABLE IF NOT EXISTS "{LockTableName}"
         (
             id         INTEGER PRIMARY KEY,
             owner      TEXT NOT NULL,
             locked_on  TEXT NOT NULL,
             release_on TEXT NOT NULL
         );
         """;

    private string GetMigrationLock() => $"SELECT release_on FROM \"{LockTableName}\" WHERE id = 1";

    // Insert when the table is empty; take over only when the stored release_on is
    // already in the past. SQLite compares the ISO-8601 UTC text lexicographically,
    // which is the same order as chronologically, so the predicate needs no date
    // functions. Zero rows affected means a live lock, which is the only case the
    // caller treats as unavailable.
    private string InsertMigrationLock() =>
        $"""
         INSERT INTO "{LockTableName}" (id, owner, locked_on, release_on)
         VALUES (1, @owner, @lockedOn, @releaseOn)
         ON CONFLICT (id) DO UPDATE SET
             owner      = excluded.owner,
             locked_on  = excluded.locked_on,
             release_on = excluded.release_on
         WHERE "{LockTableName}".release_on < @now
         """;

    // Scoped to the acquisition's own token, so a runner whose lock has already been
    // taken over cannot delete its successor's row.
    private string DeleteMigrationLock() => $"DELETE FROM \"{LockTableName}\" WHERE id = 1 AND owner = @owner";

    // ---- helpers ----------------------------------------------------------

    private static string Placeholders( int count )
    {
        var builder = new StringBuilder( count * 5 );

        for ( var i = 0; i < count; i++ )
        {
            if ( i > 0 )
                builder.Append( ", " );
            builder.Append( "@p" ).Append( i.ToString( CultureInfo.InvariantCulture ) );
        }

        return builder.ToString();
    }

    private static IEnumerable<IReadOnlyList<T>> Batch<T>( T[] items, int size )
    {
        for ( var offset = 0; offset < items.Length; offset += size )
        {
            var length = Math.Min( size, items.Length - offset );
            var batch = new T[length];
            Array.Copy( items, offset, batch, 0, length );
            yield return batch;
        }
    }

    // SQLite has no date type. Timestamps are stored as round-trip ISO-8601 UTC text,
    // which sorts and compares lexicographically in the same order as chronologically.
    private static string FormatTimestamp( DateTimeOffset value ) =>
        value.UtcDateTime.ToString( "o", CultureInfo.InvariantCulture );

    private static DateTimeOffset ParseTimestamp( string value ) =>
        new( DateTime.Parse( value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal ), TimeSpan.Zero );

    private static async Task ExecuteAsync( SqliteConnection connection, string sql, CancellationToken cancellationToken )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
    }

    private static async Task<HashSet<string>> ReadColumnNamesAsync( SqliteConnection connection, string tableName, CancellationToken cancellationToken )
    {
        await using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info(\"{tableName}\")";

        var names = new HashSet<string>( StringComparer.OrdinalIgnoreCase );

        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            names.Add( reader.GetString( 1 ) );

        return names;
    }

    private sealed class Disposable( Action dispose ) : IDisposable
    {
        private int _disposed;
        private Action Disposer { get; } = dispose;

        public void Dispose()
        {
            if ( Interlocked.CompareExchange( ref _disposed, 1, 0 ) == 0 )
                Disposer.Invoke();
        }
    }
}
