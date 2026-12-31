using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.SqlServer;

internal class SqlServerRecordStore : IMigrationRecordStore, ITransactionalRecordStore
{
    // A command takes at most 2100 parameters.
    private const int MaxParametersPerBatch = 1000;

    private const int RecordIdLength = 255;

    private readonly SqlServerConnectionFactory _connectionFactory;
    private readonly SqlServerMigrationOptions _options;
    private readonly ILogger<SqlServerRecordStore> _logger;

    private readonly string _schema;
    private readonly string _ledger;
    private readonly string _replaces;
    private readonly string _lock;

    public SqlServerRecordStore(
        SqlServerConnectionFactory connectionFactory,
        SqlServerMigrationOptions options,
        ILogger<SqlServerRecordStore> logger )
    {
        _connectionFactory = connectionFactory ?? throw new ArgumentNullException( nameof( connectionFactory ) );
        _options = options ?? throw new ArgumentNullException( nameof( options ) );
        _logger = logger;

        // Names are written into the SQL text, because parameters bind values only. Reject
        // anything but a plain identifier here, so a configuration mistake fails at startup.
        _schema = Identifier( options.SchemaName, nameof( options.SchemaName ) );
        _ledger = $"[{_schema}].[{Identifier( options.TableName, nameof( options.TableName ) )}]";
        _replaces = $"[{_schema}].[{Identifier( options.ReplacesName, nameof( options.ReplacesName ) )}]";
        _lock = $"[{_schema}].[{Identifier( options.LockName, nameof( options.LockName ) )}]";
    }

    private static string Identifier( string value, string optionName )
    {
        // 100 leaves room for the constraint and index names that are built from it.
        if ( string.IsNullOrEmpty( value ) || value.Length > 100 || value.Any( c => !char.IsLetterOrDigit( c ) && c != '_' ) )
            throw new ArgumentException( $"{optionName} `{value}` is not valid: use up to 100 letters, digits and underscores.", optionName );

        return value;
    }

    // ---- sessions ---------------------------------------------------------

    // Every ledger statement runs through a session, so that it uses the ambient Tier-2
    // transaction when there is one (ADR-0028). A second connection would block on the rows
    // that transaction has locked.
    private sealed class LedgerSession : IAsyncDisposable
    {
        private readonly SqlConnection _connection;
        private readonly SqlTransaction _transaction;
        private readonly bool _owned;

        private LedgerSession( SqlConnection connection, SqlTransaction transaction, bool owned )
        {
            _connection = connection;
            _transaction = transaction;
            _owned = owned;
        }

        public static async Task<LedgerSession> OpenAsync(
            SqlServerConnectionFactory factory,
            bool transactional = false,
            CancellationToken cancellationToken = default )
        {
            if ( MigrationContext.Current?.AmbientTransaction is SqlServerMigrationTransaction ambient )
                return new LedgerSession( ambient.Connection, ambient.Transaction, owned: false );

            var connection = await factory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

            try
            {
                var transaction = transactional
                    ? (SqlTransaction) await connection.BeginTransactionAsync( cancellationToken ).ConfigureAwait( false )
                    : null;

                return new LedgerSession( connection, transaction, owned: true );
            }
            catch
            {
                await connection.DisposeAsync().ConfigureAwait( false );
                throw;
            }
        }

        public SqlCommand CreateCommand( string sql ) => new( sql, _connection, _transaction );

        // An ambient transaction is the runner's to commit.
        public async Task CompleteAsync()
        {
            if ( _owned && _transaction != null )
                await _transaction.CommitAsync().ConfigureAwait( false );
        }

        public async ValueTask DisposeAsync()
        {
            if ( !_owned )
                return;

            if ( _transaction != null )
                await _transaction.DisposeAsync().ConfigureAwait( false );

            await _connection.DisposeAsync().ConfigureAwait( false );
        }
    }

    // ---- IMigrationRecordStore --------------------------------------------

    public async Task InitializeAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( InitializeAsync ) );

        await using var connection = await _connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
        await using var transaction = (SqlTransaction) await connection.BeginTransactionAsync( cancellationToken ).ConfigureAwait( false );

        // The runner calls this before it takes the migration lock, and checking for an
        // object and creating it are separate steps, so two runners that start together on a
        // new database would both try to create it. The application lock makes them take
        // turns. It belongs to the transaction, which releases it however this ends.
        await using ( var command = new SqlCommand( InitializeScript(), connection, transaction ) )
        {
            command.Parameters.Add( "@resource", SqlDbType.NVarChar, 255 ).Value = $"hyperbee.migrations:{_schema}";
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }

        await transaction.CommitAsync( cancellationToken ).ConfigureAwait( false );
    }

    public async Task<IDisposable> CreateLockAsync()
    {
        _logger.LogDebug( "Running {action}", nameof( CreateLockAsync ) );

        // Renewal and release are scoped to this token, so a runner that lost its lock cannot
        // touch the row of the runner that took over.
        var owner = Guid.NewGuid();

        bool acquired;
        DateTime? expiredOn = null;

        try
        {
            await using var connection = await _connectionFactory.OpenConnectionAsync().ConfigureAwait( false );
            await using var command = new SqlCommand( AcquireLockScript(), connection );

            AddLockParameters( command, owner );

            // One row when this runner now holds the lock, none when another one does.
            await using var reader = await command.ExecuteReaderAsync().ConfigureAwait( false );
            acquired = await reader.ReadAsync().ConfigureAwait( false );

            if ( acquired && !await reader.IsDBNullAsync( 0 ).ConfigureAwait( false ) )
                expiredOn = reader.GetDateTime( 0 );
        }
        catch ( Exception ex )
        {
            _logger.LogError( ex, "{action} unable to create database lock", nameof( CreateLockAsync ) );
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable.", ex );
        }

        if ( !acquired )
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable." );

        if ( expiredOn.HasValue )
            _logger.LogWarning( "{action} Lock expired on {releaseOn}", nameof( CreateLockAsync ), DateTime.SpecifyKind( expiredOn.Value, DateTimeKind.Utc ) );

        return new RenewingLock( _options.LockMaxLifetime, stop => RenewLockAsync( owner, stop ), () => ReleaseLock( owner ), _logger );
    }

    private async Task<bool> RenewLockAsync( Guid owner, CancellationToken cancellationToken )
    {
        await using var connection = await _connectionFactory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
        await using var command = new SqlCommand( $"UPDATE {_lock} SET release_on = DATEADD(millisecond, @milliseconds, DATEADD(second, @seconds, SYSUTCDATETIME())) WHERE id = 1 AND owner = @owner", connection );
        AddLockParameters( command, owner );
        return await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false ) == 1;
    }

    private void AddLockParameters( SqlCommand command, Guid owner )
    {
        // Whole seconds and the remainder separately: DATEADD takes an int, and an int of
        // milliseconds is only 24 days.
        var lifetime = _options.LockMaxLifetime;
        command.Parameters.Add( "@owner", SqlDbType.UniqueIdentifier ).Value = owner;
        command.Parameters.Add( "@seconds", SqlDbType.Int ).Value = (int) Math.Min( int.MaxValue, Math.Floor( lifetime.TotalSeconds ) );
        command.Parameters.Add( "@milliseconds", SqlDbType.Int ).Value = lifetime.Milliseconds;
    }

    private void ReleaseLock( Guid owner )
    {
        _logger.LogInformation( "{action} disposing lock", nameof( CreateLockAsync ) );

        try
        {
            using var connection = _connectionFactory.OpenConnection();
            using var command = new SqlCommand( $"DELETE FROM {_lock} WHERE id = 1 AND owner = @owner", connection );
            command.Parameters.Add( "@owner", SqlDbType.UniqueIdentifier ).Value = owner;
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
        ArgumentNullException.ThrowIfNull( recordId );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ExistsAsync ), recordId );

        await using var session = await LedgerSession.OpenAsync( _connectionFactory ).ConfigureAwait( false );
        await using var command = session.CreateCommand( $"SELECT 1 FROM {_ledger} WHERE record_id = @id" );
        AddRecordId( command, "@id", recordId );

        return await command.ExecuteScalarAsync().ConfigureAwait( false ) != null;
    }

    public async Task<MigrationRecord> ReadAsync( string recordId )
    {
        ArgumentNullException.ThrowIfNull( recordId );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ReadAsync ), recordId );

        await using var session = await LedgerSession.OpenAsync( _connectionFactory ).ConfigureAwait( false );
        return await ReadAsync( session, recordId, CancellationToken.None ).ConfigureAwait( false );
    }

    private async Task<MigrationRecord> ReadAsync( LedgerSession session, string recordId, CancellationToken cancellationToken )
    {
        await using var command = session.CreateCommand(
            $"SELECT record_id, run_on, checksum, kind FROM {_ledger} WHERE record_id = @id; " +
            $"SELECT version FROM {_replaces} WHERE record_id = @id ORDER BY version;" );
        AddRecordId( command, "@id", recordId );

        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );

        if ( !await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            return null;

        var id = reader.GetString( 0 );
        var runOn = reader.GetDateTimeOffset( 1 );
        var checksum = reader.IsDBNull( 2 ) ? null : reader.GetString( 2 );
        var kind = (MigrationRecordKind) reader.GetByte( 3 );

        var replaces = new List<long>();

        await reader.NextResultAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            replaces.Add( reader.GetInt64( 0 ) );

        var record = new MigrationRecord
        {
            Id = id,
            RunOn = runOn,
            Checksum = checksum,
            Kind = kind,
            Replaces = replaces.ToArray()
        };

        record.EnsureLedgerIntegrity();
        return record;
    }

    public async Task DeleteAsync( string recordId )
    {
        ArgumentNullException.ThrowIfNull( recordId );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( DeleteAsync ), recordId );

        // The foreign key removes the replaces rows.
        await using var session = await LedgerSession.OpenAsync( _connectionFactory ).ConfigureAwait( false );
        await using var command = session.CreateCommand( $"DELETE FROM {_ledger} WHERE record_id = @id" );
        AddRecordId( command, "@id", recordId );

        await command.ExecuteNonQueryAsync().ConfigureAwait( false );
    }

    public async Task WriteAsync( string recordId )
    {
        ArgumentNullException.ThrowIfNull( recordId );

        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( WriteAsync ), recordId );

        await using var session = await LedgerSession.OpenAsync( _connectionFactory ).ConfigureAwait( false );
        await using var command = session.CreateCommand( $"INSERT INTO {_ledger} (record_id, run_on) VALUES (@id, @runOn)" );
        AddRecordId( command, "@id", recordId );
        command.Parameters.Add( "@runOn", SqlDbType.DateTimeOffset ).Value = DateTimeOffset.UtcNow;

        await command.ExecuteNonQueryAsync().ConfigureAwait( false );
    }

    public async Task<WriteOutcome> WriteAsync(
        MigrationRecord record,
        WritePrecondition precondition = WritePrecondition.None,
        CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( record );

        record.EnsureLedgerIntegrity();

        _logger.LogDebug( "Running {action} (record-bearing) with `{recordId}` precondition={precondition}",
            nameof( WriteAsync ), record.Id, precondition );

        // The ledger row and its replaces rows must land together.
        await using var session = await LedgerSession.OpenAsync( _connectionFactory, transactional: true, cancellationToken ).ConfigureAwait( false );

        bool written;

        await using ( var command = session.CreateCommand( precondition == WritePrecondition.MustNotExist ? InsertScript() : UpsertScript() ) )
        {
            AddRecordId( command, "@id", record.Id );
            command.Parameters.Add( "@runOn", SqlDbType.DateTimeOffset ).Value = record.RunOn;
            command.Parameters.Add( "@checksum", SqlDbType.NVarChar, -1 ).Value = (object) record.Checksum ?? DBNull.Value;
            command.Parameters.Add( "@kind", SqlDbType.TinyInt ).Value = (byte) record.Kind;

            // A selected count rather than ExecuteNonQuery's, which is -1 when the server is
            // configured to run connections with NOCOUNT on.
            written = (int) await command.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false ) > 0;
        }

        if ( !written )
        {
            var existing = await ReadAsync( session, record.Id, cancellationToken ).ConfigureAwait( false );
            await session.CompleteAsync().ConfigureAwait( false );

            return existing != null && string.Equals( existing.Checksum, record.Checksum, StringComparison.Ordinal )
                ? WriteOutcome.AlreadyExistsBenign
                : WriteOutcome.PreconditionFailed;
        }

        await WriteReplacesAsync( session, record, cancellationToken ).ConfigureAwait( false );
        await session.CompleteAsync().ConfigureAwait( false );

        return WriteOutcome.Created;
    }

    private async Task WriteReplacesAsync( LedgerSession session, MigrationRecord record, CancellationToken cancellationToken )
    {
        if ( record.Replaces == null || record.Replaces.Length == 0 )
            return;

        await using var command = session.CreateCommand( $"INSERT INTO {_replaces} (record_id, version) VALUES (@id, @version)" );
        AddRecordId( command, "@id", record.Id );
        var parameter = command.Parameters.Add( "@version", SqlDbType.BigInt );

        foreach ( var version in record.Replaces.Distinct() )
        {
            parameter.Value = version;
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }
    }

    public async Task<ReadOnlyIdSet> IntersectWithAppliedAsync(
        IEnumerable<string> candidateIds,
        CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( candidateIds );

        // CONTRACT (ADR-0027): existence by id, whatever the kind. The interruption pre-scan
        // looks up InProgress sentinels through this method.
        var found = new HashSet<string>( StringComparer.Ordinal );

        await QueryInBatchesAsync(
            candidateIds,
            names => $"SELECT record_id FROM {_ledger} WHERE record_id IN ({names})",
            AddRecordId,
            reader => found.Add( reader.GetString( 0 ) ),
            cancellationToken ).ConfigureAwait( false );

        return found;
    }

    public async Task<ReadOnlyIdSet> ReadRecordIdsAsync( CancellationToken cancellationToken = default )
    {
        var ids = new HashSet<string>( StringComparer.Ordinal );
        await using var session = await LedgerSession.OpenAsync( _connectionFactory, cancellationToken: cancellationToken ).ConfigureAwait( false );
        await using var command = session.CreateCommand( $"SELECT record_id FROM {_ledger}" );

        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            ids.Add( reader.GetString( 0 ) );

        return ids;
    }

    public async Task<ReadOnlyVersionSet> IntersectWithSquashedAsync(
        IEnumerable<long> versions,
        CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( versions );

        // Transitive squash satisfaction (ADR-0019 A6): a version that a Squash row replaces
        // counts as applied, although it has no row of its own.
        var covered = new HashSet<long>();

        await QueryInBatchesAsync(
            versions,
            names => $"SELECT DISTINCT r.version FROM {_replaces} r JOIN {_ledger} l ON l.record_id = r.record_id " +
                     $"WHERE l.kind = {(int) MigrationRecordKind.Squash} AND r.version IN ({names})",
            ( command, name, version ) => command.Parameters.Add( name, SqlDbType.BigInt ).Value = version,
            reader => covered.Add( reader.GetInt64( 0 ) ),
            cancellationToken ).ConfigureAwait( false );

        return covered;
    }

    private async Task QueryInBatchesAsync<T>(
        IEnumerable<T> values,
        Func<string, string> sql,
        Action<SqlCommand, string, T> addParameter,
        Action<SqlDataReader> read,
        CancellationToken cancellationToken )
    {
        LedgerSession session = null;

        try
        {
            foreach ( var batch in values.Chunk( MaxParametersPerBatch ) )
            {
                session ??= await LedgerSession.OpenAsync( _connectionFactory, cancellationToken: cancellationToken ).ConfigureAwait( false );

                var names = batch.Select( ( _, i ) => "@p" + i.ToString( CultureInfo.InvariantCulture ) ).ToArray();
                await using var command = session.CreateCommand( sql( string.Join( ", ", names ) ) );

                for ( var i = 0; i < batch.Length; i++ )
                    addParameter( command, names[i], batch[i] );

                await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
                while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                    read( reader );
            }
        }
        finally
        {
            if ( session != null )
                await session.DisposeAsync().ConfigureAwait( false );
        }
    }

    // ---- ITransactionalRecordStore ----------------------------------------

    // ADR-0028. SQL Server can roll back DDL and DML alike, with a few exceptions such as
    // CREATE DATABASE, so this is always available.
    public async Task<IMigrationTransactionScope> BeginTransactionAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( BeginTransactionAsync ) );
        return await SqlServerMigrationTransaction.CreateAsync( _connectionFactory, cancellationToken ).ConfigureAwait( false );
    }

    // ---- SQL --------------------------------------------------------------

    // record_id has a binary collation so that ids compare exactly, as they do in the other
    // providers, whatever the collation of the database. CREATE SCHEMA must be alone in its
    // batch, hence the EXEC.
    private string InitializeScript() =>
        $"""
         SET XACT_ABORT ON;

         DECLARE @result int;
         EXEC @result = sp_getapplock @Resource = @resource, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 20000;
         IF @result < 0 THROW 50000, 'Another process is creating the migration tables and did not finish in time.', 1;

         IF SCHEMA_ID(N'{_schema}') IS NULL
             EXEC(N'CREATE SCHEMA [{_schema}]');

         IF OBJECT_ID(N'{_ledger}', N'U') IS NULL
             CREATE TABLE {_ledger}
             (
                 record_id nvarchar({RecordIdLength}) COLLATE Latin1_General_BIN2 NOT NULL,
                 run_on    datetimeoffset NOT NULL,
                 checksum  nvarchar(max) NULL,
                 kind      tinyint NOT NULL CONSTRAINT [df_{_options.TableName}_kind] DEFAULT 0,
                 CONSTRAINT [pk_{_options.TableName}] PRIMARY KEY (record_id),
                 CONSTRAINT [ck_{_options.TableName}_kind] CHECK (kind IN (0, 1, 2, 3, 4))
             );

         IF OBJECT_ID(N'{_replaces}', N'U') IS NULL
             CREATE TABLE {_replaces}
             (
                 record_id nvarchar({RecordIdLength}) COLLATE Latin1_General_BIN2 NOT NULL,
                 version   bigint NOT NULL,
                 CONSTRAINT [pk_{_options.ReplacesName}] PRIMARY KEY (record_id, version),
                 CONSTRAINT [fk_{_options.ReplacesName}] FOREIGN KEY (record_id) REFERENCES {_ledger} (record_id) ON DELETE CASCADE,
                 INDEX [ix_{_options.ReplacesName}_version] (version)
             );

         IF OBJECT_ID(N'{_lock}', N'U') IS NULL
             CREATE TABLE {_lock}
             (
                 id         int NOT NULL CONSTRAINT [pk_{_options.LockName}] PRIMARY KEY,
                 owner      uniqueidentifier NOT NULL,
                 locked_on  datetime2 NOT NULL,
                 release_on datetime2 NOT NULL
             );
         """;

    // Checking the stored expiry and writing the row are one statement, and HOLDLOCK keeps
    // the key range locked for its duration, so of several runners that find the lock free or
    // expired exactly one gets it. Times are the server's, so runner clocks do not matter.
    private string AcquireLockScript() =>
        $"""
         DECLARE @now datetime2 = SYSUTCDATETIME();
         DECLARE @release datetime2 = DATEADD(millisecond, @milliseconds, DATEADD(second, @seconds, @now));

         MERGE {_lock} WITH (HOLDLOCK) AS target
         USING (SELECT 1 AS id) AS source ON target.id = source.id
         WHEN MATCHED AND target.release_on < @now THEN
             UPDATE SET owner = @owner, locked_on = @now, release_on = @release
         WHEN NOT MATCHED THEN
             INSERT (id, owner, locked_on, release_on) VALUES (1, @owner, @now, @release)
         OUTPUT deleted.release_on;
         """;

    private string InsertScript() =>
        $"""
         INSERT INTO {_ledger} (record_id, run_on, checksum, kind)
         SELECT @id, @runOn, @checksum, @kind
         WHERE NOT EXISTS (SELECT 1 FROM {_ledger} WITH (UPDLOCK, HOLDLOCK) WHERE record_id = @id);

         SELECT @@ROWCOUNT;
         """;

    // The replaces rows of the previous version go too, and the caller writes the new ones.
    private string UpsertScript() =>
        $"""
         DELETE FROM {_replaces} WHERE record_id = @id;

         UPDATE {_ledger} WITH (UPDLOCK, HOLDLOCK) SET run_on = @runOn, checksum = @checksum, kind = @kind WHERE record_id = @id;

         IF @@ROWCOUNT = 0
             INSERT INTO {_ledger} (record_id, run_on, checksum, kind) VALUES (@id, @runOn, @checksum, @kind);

         SELECT 1;
         """;

    private static void AddRecordId( SqlCommand command, string name, string recordId )
    {
        // The driver cuts a value to the parameter's size without an error. An id that is too
        // long must reach the server whole, which then refuses to store it.
        command.Parameters.Add( name, SqlDbType.NVarChar, Math.Max( RecordIdLength, recordId.Length ) ).Value = recordId;
    }
}
