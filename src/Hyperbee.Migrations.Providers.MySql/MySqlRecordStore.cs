using System.Globalization;
using Microsoft.Extensions.Logging;
using MySqlConnector;

namespace Hyperbee.Migrations.Providers.MySql;

// Not an ITransactionalRecordStore: MySQL and MariaDB commit the open transaction before
// each DDL statement, so a rollback could not undo a migration. The runner uses the Tier-1
// sentinel (ADR-0027) instead.
internal class MySqlRecordStore : IMigrationRecordStore
{
    private const int MaxParametersPerQuery = 1000;
    private const int RecordIdLength = 255;

    private readonly MySqlDataSource _dataSource;
    private readonly MySqlMigrationOptions _options;
    private readonly ILogger<MySqlRecordStore> _logger;

    private readonly string _ledger;
    private readonly string _replaces;
    private readonly string _lock;

    public MySqlRecordStore( MySqlDataSource dataSource, MySqlMigrationOptions options, ILogger<MySqlRecordStore> logger )
    {
        _dataSource = dataSource ?? throw new ArgumentNullException( nameof( dataSource ) );
        _options = options ?? throw new ArgumentNullException( nameof( options ) );
        _logger = logger;

        // Names are written into the SQL text, because parameters bind values only. Reject
        // anything but a plain identifier here, so a configuration mistake fails at startup.
        _ledger = Identifier( options.TableName, nameof( options.TableName ) );
        _replaces = Identifier( options.ReplacesName, nameof( options.ReplacesName ) );
        _lock = Identifier( options.LockName, nameof( options.LockName ) );
    }

    private static string Identifier( string value, string optionName )
    {
        // MySQL allows 64 characters. The rest is for the constraint names built from it.
        if ( string.IsNullOrEmpty( value ) || value.Length > 50 || value.Any( c => !char.IsLetterOrDigit( c ) && c != '_' ) )
            throw new ArgumentException( $"{optionName} `{value}` is not valid: use up to 50 letters, digits and underscores.", optionName );

        return value;
    }

    public async Task InitializeAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( InitializeAsync ) );

        // Runners that start together all get here before any of them can take the lock. The
        // server handles that: CREATE TABLE IF NOT EXISTS is atomic.
        await using var connection = await _dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
        await using var command = new MySqlCommand( InitializeScript(), connection );
        await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
    }

    public async Task<IDisposable> CreateLockAsync()
    {
        _logger.LogDebug( "Running {action}", nameof( CreateLockAsync ) );

        // Renewal and release are scoped to this token, so a runner that lost its lock cannot
        // touch the row of the runner that took over.
        var owner = Guid.NewGuid().ToString( "N" );
        bool acquired;

        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync().ConfigureAwait( false );

            // Each update checks and writes in one step, so exactly one of several runners
            // succeeds. The row always exists: if it came and went, runners that insert it at
            // the same time could deadlock. Times are the server's, so runner clocks do not
            // matter.
            acquired = await TakeAsync( "owner IS NULL" ).ConfigureAwait( false );

            if ( !acquired && await TakeAsync( "release_on < UTC_TIMESTAMP(6)" ).ConfigureAwait( false ) )
            {
                acquired = true;
                _logger.LogWarning( "{action} Lock expired, taking it over", nameof( CreateLockAsync ) );
            }

            async Task<bool> TakeAsync( string condition )
            {
                await using var command = new MySqlCommand(
                    $"UPDATE `{_lock}` SET owner = @owner, locked_on = UTC_TIMESTAMP(6), release_on = UTC_TIMESTAMP(6) + INTERVAL @lifetime MICROSECOND " +
                    $"WHERE id = 1 AND {condition}", connection );
                command.Parameters.AddWithValue( "@owner", owner );
                command.Parameters.AddWithValue( "@lifetime", _options.LockMaxLifetime.Ticks / 10 );
                return await command.ExecuteNonQueryAsync().ConfigureAwait( false ) > 0;
            }
        }
        catch ( Exception ex )
        {
            _logger.LogError( ex, "{action} unable to create database lock", nameof( CreateLockAsync ) );
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable.", ex );
        }

        if ( !acquired )
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable." );

        return new RenewingLock( _options.LockMaxLifetime, stop => RenewLockAsync( owner, stop ), () => ReleaseLock( owner ), _logger );
    }

    private async Task<bool> RenewLockAsync( string owner, CancellationToken cancellationToken )
    {
        await using var connection = await _dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
        await using var command = new MySqlCommand( $"UPDATE `{_lock}` SET release_on = UTC_TIMESTAMP(6) + INTERVAL @lifetime MICROSECOND WHERE id = 1 AND owner = @owner", connection );
        command.Parameters.AddWithValue( "@owner", owner );
        command.Parameters.AddWithValue( "@lifetime", _options.LockMaxLifetime.Ticks / 10 );
        return await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false ) > 0;
    }

    private void ReleaseLock( string owner )
    {
        _logger.LogInformation( "{action} disposing lock", nameof( CreateLockAsync ) );

        try
        {
            using var connection = _dataSource.OpenConnection();
            using var command = new MySqlCommand( $"UPDATE `{_lock}` SET owner = NULL, locked_on = NULL, release_on = NULL WHERE id = 1 AND owner = @owner", connection );
            command.Parameters.AddWithValue( "@owner", owner );
            command.ExecuteNonQuery();
        }
        catch ( Exception ex )
        {
            _logger.LogCritical( ex, "{action} unable to remove database lock", nameof( CreateLockAsync ) );
            throw;
        }
    }

    public async Task<bool> ExistsAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ExistsAsync ), recordId );

        await using var connection = await _dataSource.OpenConnectionAsync().ConfigureAwait( false );
        await using var command = new MySqlCommand( $"SELECT 1 FROM `{_ledger}` WHERE record_id = @id", connection );
        command.Parameters.AddWithValue( "@id", recordId );

        return await command.ExecuteScalarAsync().ConfigureAwait( false ) != null;
    }

    public async Task<MigrationRecord> ReadAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ReadAsync ), recordId );

        await using var connection = await _dataSource.OpenConnectionAsync().ConfigureAwait( false );
        await using var command = new MySqlCommand(
            $"SELECT record_id, run_on, checksum, kind FROM `{_ledger}` WHERE record_id = @id; " +
            $"SELECT version FROM `{_replaces}` WHERE record_id = @id ORDER BY version;", connection );
        command.Parameters.AddWithValue( "@id", recordId );

        await using var reader = await command.ExecuteReaderAsync().ConfigureAwait( false );

        if ( !await reader.ReadAsync().ConfigureAwait( false ) )
            return null;

        var id = reader.GetString( 0 );
        var runOn = DateTime.SpecifyKind( reader.GetDateTime( 1 ), DateTimeKind.Utc );
        var checksum = reader.IsDBNull( 2 ) ? null : reader.GetString( 2 );
        var kind = (MigrationRecordKind) reader.GetByte( 3 );
        var replaces = new List<long>();

        await reader.NextResultAsync().ConfigureAwait( false );
        while ( await reader.ReadAsync().ConfigureAwait( false ) )
            replaces.Add( reader.GetInt64( 0 ) );

        var record = new MigrationRecord
        {
            Id = id,
            RunOn = new DateTimeOffset( runOn ),
            Checksum = checksum,
            Kind = kind,
            Replaces = replaces.ToArray()
        };

        record.EnsureLedgerIntegrity();
        return record;
    }

    public async Task DeleteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( DeleteAsync ), recordId );

        // The foreign key removes the replaces rows.
        await using var connection = await _dataSource.OpenConnectionAsync().ConfigureAwait( false );
        await using var command = new MySqlCommand( $"DELETE FROM `{_ledger}` WHERE record_id = @id", connection );
        command.Parameters.AddWithValue( "@id", recordId );
        await command.ExecuteNonQueryAsync().ConfigureAwait( false );
    }

    public async Task WriteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( WriteAsync ), recordId );

        await using var connection = await _dataSource.OpenConnectionAsync().ConfigureAwait( false );
        await InsertAsync( connection, null, new MigrationRecord { Id = recordId, RunOn = DateTimeOffset.UtcNow }, "", default ).ConfigureAwait( false );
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

        try
        {
            await using var connection = await _dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

            // The ledger row and its replaces rows must land together.
            await using var transaction = await connection.BeginTransactionAsync( cancellationToken ).ConfigureAwait( false );

            await InsertAsync(
                connection, transaction, record,
                precondition == WritePrecondition.MustNotExist
                    ? ""
                    : "ON DUPLICATE KEY UPDATE run_on = VALUES(run_on), checksum = VALUES(checksum), kind = VALUES(kind)",
                cancellationToken ).ConfigureAwait( false );

            await using ( var delete = new MySqlCommand( $"DELETE FROM `{_replaces}` WHERE record_id = @id", connection, transaction ) )
            {
                delete.Parameters.AddWithValue( "@id", record.Id );
                await delete.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
            }

            foreach ( var version in (record.Replaces ?? []).Distinct() )
            {
                await using var insert = new MySqlCommand( $"INSERT INTO `{_replaces}` (record_id, version) VALUES (@id, @version)", connection, transaction );
                insert.Parameters.AddWithValue( "@id", record.Id );
                insert.Parameters.AddWithValue( "@version", version );
                await insert.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
            }

            await transaction.CommitAsync( cancellationToken ).ConfigureAwait( false );
            return WriteOutcome.Created;
        }
        catch ( MySqlException ex ) when ( precondition == WritePrecondition.MustNotExist && ex.ErrorCode == MySqlErrorCode.DuplicateKeyEntry )
        {
            var existing = await ReadAsync( record.Id ).ConfigureAwait( false );

            return existing != null && string.Equals( existing.Checksum, record.Checksum, StringComparison.Ordinal )
                ? WriteOutcome.AlreadyExistsBenign
                : WriteOutcome.PreconditionFailed;
        }
    }

    private async Task InsertAsync( MySqlConnection connection, MySqlTransaction transaction, MigrationRecord record, string onDuplicate, CancellationToken cancellationToken )
    {
        // Without strict mode the server cuts a long value and only warns, and two ids that
        // share their first 255 characters would then count as one migration.
        if ( record.Id.Length > RecordIdLength )
            throw new MigrationException( $"The record id `{record.Id}` is longer than {RecordIdLength} characters." );

        await using var command = new MySqlCommand(
            $"INSERT INTO `{_ledger}` (record_id, run_on, checksum, kind) VALUES (@id, @runOn, @checksum, @kind) {onDuplicate}", connection, transaction );
        command.Parameters.AddWithValue( "@id", record.Id );
        command.Parameters.AddWithValue( "@runOn", record.RunOn.UtcDateTime );
        command.Parameters.AddWithValue( "@checksum", record.Checksum );
        command.Parameters.AddWithValue( "@kind", (byte) record.Kind );
        await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
    }

    public async Task<ReadOnlyIdSet> IntersectWithAppliedAsync(
        IEnumerable<string> candidateIds,
        CancellationToken cancellationToken = default )
    {
        // CONTRACT (ADR-0027): existence by id, whatever the kind. The interruption pre-scan
        // looks up InProgress sentinels through this method.
        var found = new HashSet<string>( StringComparer.Ordinal );

        await QueryAsync(
            candidateIds ?? throw new ArgumentNullException( nameof( candidateIds ) ),
            names => $"SELECT record_id FROM `{_ledger}` WHERE record_id IN ({names})",
            reader => found.Add( reader.GetString( 0 ) ),
            cancellationToken ).ConfigureAwait( false );

        return found;
    }

    public async Task<ReadOnlyIdSet> ReadRecordIdsAsync( CancellationToken cancellationToken = default )
    {
        var ids = new HashSet<string>( StringComparer.Ordinal );
        await using var connection = await _dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
        await using var command = new MySqlCommand( $"SELECT record_id FROM `{_ledger}`", connection );

        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            ids.Add( reader.GetString( 0 ) );

        return ids;
    }

    public async Task<ReadOnlyVersionSet> IntersectWithSquashedAsync(
        IEnumerable<long> versions,
        CancellationToken cancellationToken = default )
    {
        // Transitive squash satisfaction (ADR-0019 A6): a version that a Squash row replaces
        // counts as applied, although it has no row of its own.
        var covered = new HashSet<long>();

        await QueryAsync(
            versions ?? throw new ArgumentNullException( nameof( versions ) ),
            names => $"SELECT DISTINCT r.version FROM `{_replaces}` r JOIN `{_ledger}` l ON l.record_id = r.record_id " +
                     $"WHERE l.kind = {(int) MigrationRecordKind.Squash} AND r.version IN ({names})",
            reader => covered.Add( reader.GetInt64( 0 ) ),
            cancellationToken ).ConfigureAwait( false );

        return covered;
    }

    private async Task QueryAsync<T>(
        IEnumerable<T> values,
        Func<string, string> sql,
        Action<MySqlDataReader> read,
        CancellationToken cancellationToken )
    {
        var all = values.ToArray();

        if ( all.Length == 0 )
            return;

        await using var connection = await _dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        for ( var start = 0; start < all.Length; start += MaxParametersPerQuery )
        {
            await using var command = new MySqlCommand { Connection = connection };
            var names = new List<string>();

            foreach ( var value in all.Skip( start ).Take( MaxParametersPerQuery ) )
            {
                names.Add( "@p" + names.Count.ToString( CultureInfo.InvariantCulture ) );
                command.Parameters.AddWithValue( names[^1], value );
            }

            command.CommandText = sql( string.Join( ", ", names ) );

            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
            while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                read( reader );
        }
    }

    // record_id has a binary collation so that ids compare exactly, as they do in the other
    // providers, whatever the collation of the database. InnoDB is named because the foreign
    // key and the lock both depend on it.
    private string InitializeScript() =>
        $"""
         CREATE TABLE IF NOT EXISTS `{_ledger}`
         (
             record_id varchar({RecordIdLength}) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL PRIMARY KEY,
             run_on    datetime(6) NOT NULL,
             checksum  longtext NULL,
             kind      tinyint unsigned NOT NULL DEFAULT 0,
             CONSTRAINT `ck_{_ledger}_kind` CHECK (kind IN (0, 1, 2, 3, 4))
         ) ENGINE = InnoDB;

         CREATE TABLE IF NOT EXISTS `{_replaces}`
         (
             record_id varchar({RecordIdLength}) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
             version   bigint NOT NULL,
             PRIMARY KEY (record_id, version),
             INDEX `ix_{_replaces}_version` (version),
             CONSTRAINT `fk_{_replaces}` FOREIGN KEY (record_id) REFERENCES `{_ledger}` (record_id) ON DELETE CASCADE
         ) ENGINE = InnoDB;

         CREATE TABLE IF NOT EXISTS `{_lock}`
         (
             id         int NOT NULL PRIMARY KEY,
             owner      char(32) NULL,
             locked_on  datetime(6) NULL,
             release_on datetime(6) NULL
         ) ENGINE = InnoDB;

         INSERT IGNORE INTO `{_lock}` (id) VALUES (1);
         """;
}
