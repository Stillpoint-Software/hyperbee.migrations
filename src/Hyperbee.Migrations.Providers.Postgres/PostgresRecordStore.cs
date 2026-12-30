using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;

namespace Hyperbee.Migrations.Providers.Postgres;

internal class PostgresRecordStore : IMigrationRecordStore, ITransactionalRecordStore
{
    private readonly NpgsqlDataSource _dataSource;
    private readonly PostgresMigrationOptions _options;
    private readonly ILogger<PostgresRecordStore> _logger;
    private bool? _transactionalDdl;

    public PostgresRecordStore(
        NpgsqlDataSource dataSource,
        PostgresMigrationOptions options,
        ILogger<PostgresRecordStore> logger )
    {
        _dataSource = dataSource;
        _options = options;
        _logger = logger;
    }

    public async Task InitializeAsync( CancellationToken cancellationToken = default )
    {
        // wait for system ready
        _logger.LogDebug( "Running {action}", nameof( InitializeAsync ) );

        // Runners that start together all get here, because the lock table does not exist
        // yet, and IF NOT EXISTS does not stop two sessions from creating the same object.
        // Every statement here can run again, and then finds what the other session made.
        for ( var attempt = 1; ; attempt++ )
        {
            try
            {
                await CreateTablesAsync( cancellationToken ).ConfigureAwait( false );
                return;
            }
            catch ( PostgresException ex ) when ( attempt < 10 && IsCreationConflict( ex ) )
            {
                _logger.LogDebug( ex, "{action} conflicted with another session, retrying", nameof( InitializeAsync ) );
                await Task.Delay( attempt * Random.Shared.Next( 50, 150 ), cancellationToken ).ConfigureAwait( false );
            }
        }
    }

    private static bool IsCreationConflict( PostgresException exception ) => exception.SqlState is
        PostgresErrorCodes.UniqueViolation or // in the system catalog
        PostgresErrorCodes.DuplicateSchema or
        PostgresErrorCodes.DuplicateTable or
        PostgresErrorCodes.DuplicateColumn or
        PostgresErrorCodes.DuplicateObject or
        PostgresErrorCodes.DeadlockDetected or
        PostgresErrorCodes.SerializationFailure;

    private async Task CreateTablesAsync( CancellationToken cancellationToken )
    {
        await using ( var createCommand = _dataSource.CreateCommand( CreateMigrationTable() ) )
            await createCommand.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );

        // ADR-0027: a ledger from before the InProgress kind (4) has a constraint that rejects
        // it, or has none. Both need the current one.
        await using var checkCommand = _dataSource.CreateCommand( GetKindConstraint() );
        var constraint = await checkCommand.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false ) as string;

        if ( constraint?.Contains( '4' ) == true )
            return;

        await using var upgradeCommand = _dataSource.CreateCommand( UpgradeKindConstraint() );
        await upgradeCommand.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
    }

    public async Task<IDisposable> CreateLockAsync()
    {
        _logger.LogDebug( "Running {action}", nameof( CreateLockAsync ) );

        // The acquired row's locked_on, which identifies this acquisition on release. A
        // takeover needs the previous release_on to have passed, so a successor's
        // locked_on is always later than ours.
        DateTime? lockedOn = null;
        DateTime? previousReleaseOn = null;

        try
        {
            await using var command = _dataSource.CreateCommand( AcquireMigrationLock() );
            command.Parameters.AddWithValue( "maxLifetime", NpgsqlDbType.Interval, _options.LockMaxLifetime );
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait( false );

            if ( await reader.ReadAsync().ConfigureAwait( false ) )
            {
                lockedOn = reader.GetFieldValue<DateTime>( 0 );
                previousReleaseOn = reader.IsDBNull( 1 ) ? null : reader.GetFieldValue<DateTime>( 1 );
            }
        }
        catch ( Exception ex )
        {
            _logger.LogError( ex, "{action} unable to create database lock", nameof( CreateLockAsync ) );
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable.", ex );
        }

        if ( lockedOn == null )
        {
            _logger.LogWarning( "{action} Lock already exists", nameof( CreateLockAsync ) );
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable." );
        }

        // An earlier runner stopped without releasing: worth telling whoever reads the log.
        if ( previousReleaseOn < lockedOn )
            _logger.LogWarning( "{action} Lock expired on {releaseOn}, taking it over", nameof( CreateLockAsync ), previousReleaseOn );

        return new RenewingLock( _options.LockMaxLifetime, RenewAsync, Release, _logger );

        async Task<bool> RenewAsync( CancellationToken cancellationToken )
        {
            await using var command = _dataSource.CreateCommand( RenewMigrationLock() );
            command.Parameters.AddWithValue( "maxLifetime", NpgsqlDbType.Interval, _options.LockMaxLifetime );
            command.Parameters.AddWithValue( "lockedOn", NpgsqlDbType.Timestamp, lockedOn.Value );
            return await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false ) == 1;
        }

        void Release()
        {
            _logger.LogInformation( "{action} disposing lock", nameof( CreateLockAsync ) );

            try
            {
                using var command = _dataSource.CreateCommand( ReleaseMigrationLock() );
                command.Parameters.AddWithValue( "lockedOn", NpgsqlDbType.Timestamp, lockedOn.Value );
                command.ExecuteNonQuery();
            }
            catch ( Exception ex )
            {
                _logger.LogCritical( ex, "{action} unable to remove database lock", nameof( CreateLockAsync ) );
                throw;
            }
        }
    }

    public async Task<bool> ExistsAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ExistsAsync ), recordId );

        var command = _dataSource.CreateCommand( GetMigrationRecord( recordId ) );
        var id = await command.ExecuteScalarAsync();

        _logger.LogDebug( "{action} found `{recordId}`", nameof( ExistsAsync ), id );

        return id != null;
    }

    public async Task<MigrationRecord> ReadAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ReadAsync ), recordId );

        var command = _dataSource.CreateCommand( GetMigrationRecordFull( recordId ) );
        await using var reader = await command.ExecuteReaderAsync();

        if ( !await reader.ReadAsync() )
            return null;

        // checksum (NULL on pre-checksum-era rows), kind (defaults to 0 = Migration),
        // replaces (NULL or empty array on pre-squash-era rows)
        var checksum = reader.IsDBNull( 2 ) ? null : reader.GetString( 2 );
        var kind = (MigrationRecordKind) reader.GetInt16( 3 );
        var replaces = reader.IsDBNull( 4 )
            ? Array.Empty<long>()
            : reader.GetFieldValue<long[]>( 4 );

        var record = new MigrationRecord
        {
            Id = reader.GetString( 0 ),
            RunOn = new DateTimeOffset( reader.GetDateTime( 1 ), TimeSpan.Zero ),
            Checksum = checksum,
            Kind = kind,
            Replaces = replaces
        };

        record.EnsureLedgerIntegrity();
        return record;
    }

    public async Task DeleteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( DeleteAsync ), recordId );

        var command = _dataSource.CreateCommand( DeleteMigrationRecord( recordId ) );
        await command.ExecuteNonQueryAsync();
    }

    public async Task WriteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( WriteAsync ), recordId );

        var command = _dataSource.CreateCommand( InsertMigrationRecord( recordId ) );
        await command.ExecuteNonQueryAsync();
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

        // Single round-trip realtime read per ADR-0019 Phase 3. Postgres treats
        // = ANY(@ids) as a parameterized array predicate that the planner can
        // satisfy with a primary-key index scan (or Bitmap Heap on large sets).
        var sql = $"SELECT record_id FROM {MigrationTableName} WHERE record_id = ANY(@ids)";
        await using var cmd = _dataSource.CreateCommand( sql );
        cmd.Parameters.AddWithValue( "ids", NpgsqlDbType.Array | NpgsqlDbType.Text, ids );

        await using var reader = await cmd.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            found.Add( reader.GetString( 0 ) );

        return found;
    }

    public async Task<ReadOnlyIdSet> ReadRecordIdsAsync( CancellationToken cancellationToken = default )
    {
        var ids = new HashSet<string>( StringComparer.Ordinal );
        await using var command = _dataSource.CreateCommand( $"SELECT record_id FROM {MigrationTableName}" );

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

        // Transitive squash satisfaction (ADR-0019 A6): a Squash row whose
        // replaces array contains v means v is satisfied even though no direct
        // Migration_<v> row exists. Postgres GIN-indexed `&&` (array overlap)
        // narrows to candidate rows; we then unnest and intersect against input.
        var sql =
            $"SELECT DISTINCT v FROM (" +
            $"  SELECT unnest(replaces) AS v FROM {MigrationTableName} WHERE kind = 1 AND replaces && @versions" +
            $") s WHERE v = ANY(@versions)";

        await using var cmd = _dataSource.CreateCommand( sql );
        cmd.Parameters.AddWithValue( "versions", NpgsqlDbType.Array | NpgsqlDbType.Bigint, inputs );

        await using var reader = await cmd.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            covered.Add( reader.GetInt64( 0 ) );

        return covered;
    }

    // ADR-0028: begin a Tier-2 transaction spanning the migration body + journal
    // write. Postgres always supports transactional DDL+DML, so there this is always
    // available (the runner publishes the scope and the body/journal enroll via
    // the ambient connection below). The migration lock + InitializeAsync run on
    // their own pooled connections outside this scope, which is intended.
    public async Task<IMigrationTransactionScope> BeginTransactionAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( BeginTransactionAsync ) );

        // A rollback that leaves tables behind is worse than none, because nothing would
        // record that the migration had started. Null selects the Tier-1 sentinel.
        if ( !await HasTransactionalDdlAsync( cancellationToken ).ConfigureAwait( false ) )
            return null;

        return await PostgresMigrationTransaction.CreateAsync( _dataSource, cancellationToken ).ConfigureAwait( false );
    }

    // CockroachDB and YugabyteDB speak the Postgres protocol, but by default CockroachDB
    // commits the open transaction before each DDL statement, and YugabyteDB commits each
    // DDL statement by itself.
    private async Task<bool> HasTransactionalDdlAsync( CancellationToken cancellationToken )
    {
        if ( _transactionalDdl == null )
        {
            await using var command = _dataSource.CreateCommand( "SELECT version()" );
            var version = (string) await command.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false );

            _transactionalDdl = !version.Contains( "CockroachDB" ) && !version.Contains( "-YB-" );
        }

        return _transactionalDdl.Value;
    }

    // Creates a command on the ambient Tier-2 transaction's connection when one is
    // active for this migration (ADR-0028), otherwise a pooled command from the
    // data source. Enrolling the journal write in the ambient transaction is what
    // makes body + ledger commit atomically.
    private NpgsqlCommand CreateLedgerCommand( string sql )
    {
        if ( MigrationContext.Current?.AmbientTransaction is PostgresMigrationTransaction ambient )
            return new NpgsqlCommand( sql, ambient.Connection, ambient.Transaction );
        return _dataSource.CreateCommand( sql );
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

        // MustNotExist: parameterized INSERT ... ON CONFLICT DO NOTHING; check rows-affected.
        // None: parameterized UPSERT.
        var sql = precondition == WritePrecondition.MustNotExist
            ? $"INSERT INTO {MigrationTableName} (record_id, run_on, checksum, kind, replaces) " +
              "VALUES (@id, @runOn, @checksum, @kind, @replaces) ON CONFLICT (record_id) DO NOTHING"
            : $"INSERT INTO {MigrationTableName} (record_id, run_on, checksum, kind, replaces) " +
              "VALUES (@id, @runOn, @checksum, @kind, @replaces) " +
              "ON CONFLICT (record_id) DO UPDATE SET run_on = EXCLUDED.run_on, checksum = EXCLUDED.checksum, kind = EXCLUDED.kind, replaces = EXCLUDED.replaces";

        await using var cmd = CreateLedgerCommand( sql );
        cmd.Parameters.AddWithValue( "id", record.Id );
        cmd.Parameters.AddWithValue( "runOn", record.RunOn.UtcDateTime );
        cmd.Parameters.AddWithValue( "checksum", (object) record.Checksum ?? DBNull.Value );
        cmd.Parameters.AddWithValue( "kind", (short) record.Kind );

        var replacesParam = cmd.Parameters.Add( "replaces", NpgsqlDbType.Array | NpgsqlDbType.Bigint );
        replacesParam.Value = record.Replaces?.ToArray() ?? Array.Empty<long>();

        var rows = await cmd.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );

        if ( precondition == WritePrecondition.None || rows == 1 )
            return WriteOutcome.Created;

        // MustNotExist + rows == 0: row already exists; compare checksums to decide.
        var existing = await ReadAsync( record.Id ).ConfigureAwait( false );
        if ( existing != null && string.Equals( existing.Checksum, record.Checksum, StringComparison.Ordinal ) )
            return WriteOutcome.AlreadyExistsBenign;

        return WriteOutcome.PreconditionFailed;
    }

    private string MigrationTableName => $"{_options.SchemaName}.{_options.TableName}";
    private string LockTableName => $"{_options.SchemaName}.{_options.LockName}";

    // Idempotent CREATE + ALTER: existing v2 deployments grow the new columns on first
    // initialize after upgrade. ADD COLUMN IF NOT EXISTS is supported in PG 9.6+.
    private string CreateMigrationTable() =>
        $"""
         CREATE SCHEMA IF NOT EXISTS {_options.SchemaName};

         CREATE TABLE IF NOT EXISTS {MigrationTableName}
         (
             record_id  character varying(255) PRIMARY KEY,
             run_on     timestamp without time zone NOT NULL,
             checksum   text NULL,
             kind       smallint NOT NULL DEFAULT 0
                        CONSTRAINT {_options.TableName}_kind_check CHECK (kind IN (0, 1, 2, 3, 4)),
             replaces   bigint[] NOT NULL DEFAULT ARRAY[]::bigint[]
         );

         ALTER TABLE {MigrationTableName} ADD COLUMN IF NOT EXISTS checksum text NULL;
         ALTER TABLE {MigrationTableName} ADD COLUMN IF NOT EXISTS kind smallint NOT NULL DEFAULT 0;
         ALTER TABLE {MigrationTableName} ADD COLUMN IF NOT EXISTS replaces bigint[] NOT NULL DEFAULT ARRAY[]::bigint[];

         CREATE TABLE IF NOT EXISTS {LockTableName}
         (
             id         integer PRIMARY KEY,
             locked_on  timestamp without time zone NOT NULL,
             release_on timestamp without time zone NOT NULL
         );
         """;

    private string GetKindConstraint() =>
        $"""
         SELECT pg_get_constraintdef( oid ) FROM pg_constraint
             WHERE conname = '{_options.TableName}_kind_check'
               AND conrelid = '{MigrationTableName}'::regclass
         """;

    // One statement, so that runners which start together can all run it.
    private string UpgradeKindConstraint() =>
        $"""
         ALTER TABLE {MigrationTableName}
             DROP CONSTRAINT IF EXISTS {_options.TableName}_kind_check,
             ADD CONSTRAINT {_options.TableName}_kind_check CHECK (kind IN (0, 1, 2, 3, 4))
         """;

    private string GetMigrationRecord( string recordId ) => $"SELECT record_id FROM {MigrationTableName} WHERE record_id = '{recordId}'";

    private string GetMigrationRecordFull( string recordId ) => $"SELECT record_id, run_on, checksum, kind, replaces FROM {MigrationTableName} WHERE record_id = '{recordId}'";

    private string InsertMigrationRecord( string recordId ) => $"INSERT INTO {MigrationTableName} (record_id, run_on) VALUES ('{recordId}', NOW())";

    private string DeleteMigrationRecord( string recordId ) => $"DELETE FROM {MigrationTableName} WHERE record_id = '{recordId}'";

    // One statement, so the expiry check and the write it guards cannot interleave with
    // another runner. Inserts when the table is empty and takes the row over only when it
    // has expired; a live lock returns no row. Expiry is judged by the server's clock.
    // The lifetime is a parameter because interpolating its fractional seconds would format
    // them for the runner's locale. `previous` is only for the log: it is what the row held
    // when the statement started.
    private string AcquireMigrationLock() =>
        $"""
         WITH previous AS (SELECT release_on FROM {LockTableName} WHERE id = 1)
         INSERT INTO {LockTableName} AS held (id, locked_on, release_on)
         VALUES (1, NOW(), NOW() + @maxLifetime)
         ON CONFLICT (id) DO UPDATE SET locked_on = EXCLUDED.locked_on, release_on = EXCLUDED.release_on
             WHERE held.release_on < NOW()
         RETURNING locked_on, (SELECT release_on FROM previous)
         """;

    // Scoped to one acquisition, so a runner that outlived its lock cannot delete the
    // row its successor now holds.
    private string ReleaseMigrationLock() => $"DELETE FROM {LockTableName} WHERE id = 1 AND locked_on = @lockedOn";

    private string RenewMigrationLock() => $"UPDATE {LockTableName} SET release_on = NOW() + @maxLifetime WHERE id = 1 AND locked_on = @lockedOn";
}
