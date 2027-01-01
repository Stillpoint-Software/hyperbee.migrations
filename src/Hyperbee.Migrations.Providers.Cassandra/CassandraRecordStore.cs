using System.Diagnostics;
using Cassandra;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Cassandra;

// Not an ITransactionalRecordStore: Cassandra cannot undo a schema change. The runner uses the
// Tier-1 sentinel (ADR-0027) instead.
//
// Every write is a lightweight transaction. An ordinary write to the same row gets its
// timestamp from another clock, so the database could take the older value for the newer one.
internal class CassandraRecordStore : IMigrationRecordStore
{
    private const int MaxReplicas = 3;
    private const string LockId = "lock";
    private static readonly TimeSpan SchemaWait = TimeSpan.FromSeconds( 30 );

    private readonly ISession _session;
    private readonly CassandraMigrationOptions _options;
    private readonly ILogger<CassandraRecordStore> _logger;

    public CassandraRecordStore( ISession session, CassandraMigrationOptions options, ILogger<CassandraRecordStore> logger )
    {
        _session = session ?? throw new ArgumentNullException( nameof( session ) );
        _options = options ?? throw new ArgumentNullException( nameof( options ) );
        _logger = logger;
    }

    private string Keyspace => Quote( _options.Keyspace );
    private string LedgerTable => $"{Keyspace}.{Quote( _options.TableName )}";
    private string LockTable => $"{Keyspace}.{Quote( _options.LockName )}";

    public async Task InitializeAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( InitializeAsync ) );

        // Another runner may be creating the same things at this moment, and the schema lists a
        // keyspace or table a little before statements can use it. A node that does not have the
        // table yet fails the read of the node that does, or answers with a server error.
        for ( var waited = Stopwatch.StartNew(); ; await Task.Delay( 200, cancellationToken ).ConfigureAwait( false ) )
        {
            try
            {
                await CreateMissingAsync( cancellationToken ).ConfigureAwait( false );
                await ExecuteAsync( $"SELECT record_id FROM {LedgerTable} WHERE record_id = ?", LockId ).ConfigureAwait( false );
                await ExecuteAsync( $"SELECT owner FROM {LockTable} WHERE id = ?", LockId ).ConfigureAwait( false );

                if ( await _session.Cluster.Metadata.CheckSchemaAgreementAsync().ConfigureAwait( false ) || waited.Elapsed > SchemaWait )
                    return;
            }
            catch ( DriverException ex ) when ( ex is InvalidQueryException or ReadFailureException or ServerErrorException && waited.Elapsed < SchemaWait )
            {
                _logger.LogDebug( ex, "The ledger cannot be used yet. Waiting." );
            }
        }
    }

    private async Task CreateMissingAsync( CancellationToken cancellationToken )
    {
        // Looking first lets a role without CREATE permission run migrations.
        if ( !await ExistsInSchemaAsync( "keyspaces", _options.Keyspace ).ConfigureAwait( false ) )
            await CreateAsync( $"CREATE KEYSPACE IF NOT EXISTS {Keyspace} WITH {await KeyspaceOptionsAsync().ConfigureAwait( false )}" ).ConfigureAwait( false );

        if ( !await ExistsInSchemaAsync( "tables", _options.Keyspace, _options.TableName ).ConfigureAwait( false ) )
            await CreateAsync( $"CREATE TABLE IF NOT EXISTS {LedgerTable} (record_id text PRIMARY KEY, run_on timestamp, checksum text, kind int, replaces frozen<list<bigint>>)" ).ConfigureAwait( false );

        if ( !await ExistsInSchemaAsync( "tables", _options.Keyspace, _options.LockName ).ConfigureAwait( false ) )
            await CreateAsync( $"CREATE TABLE IF NOT EXISTS {LockTable} (id text PRIMARY KEY, owner text)" ).ConfigureAwait( false );

        Task CreateAsync( string statement ) => _session.ExecuteAndAgreeAsync( new SimpleStatement( statement ), _logger, cancellationToken );
    }

    private async Task<string> KeyspaceOptionsAsync()
    {
        var replicas = _session.Cluster.AllHosts()
            .GroupBy( host => host.Datacenter )
            .Select( dataCenter => $"'{dataCenter.Key}': {Math.Min( MaxReplicas, dataCenter.Count() )}" );

        var options = $"replication = {{'class': 'NetworkTopologyStrategy', {string.Join( ", ", replicas )}}}";

        // ScyllaDB splits the tables of a new keyspace into tablets, which many versions cannot
        // combine with lightweight transactions.
        return await ExistsInSchemaAsync( "tables", "system", "tablets" ).ConfigureAwait( false )
            ? $"{options} AND tablets = {{'enabled': false}}"
            : options;
    }

    private async Task<bool> ExistsInSchemaAsync( string kind, string keyspace, string table = null )
    {
        var rows = await _session.ExecuteAsync( table == null
            ? new SimpleStatement( $"SELECT keyspace_name FROM system_schema.{kind} WHERE keyspace_name = ?", keyspace )
            : new SimpleStatement( $"SELECT table_name FROM system_schema.{kind} WHERE keyspace_name = ? AND table_name = ?", keyspace, table ) ).ConfigureAwait( false );

        return rows.Any();
    }

    public async Task<IDisposable> CreateLockAsync()
    {
        _logger.LogDebug( "Running {action}", nameof( CreateLockAsync ) );

        // Renewal and release are scoped to this token, so a runner that lost its lock cannot
        // touch the row of the runner that took over.
        var owner = Guid.NewGuid().ToString( "N" );

        try
        {
            // The database removes the row when its time to live ends.
            var row = await ExecuteAsync( $"INSERT INTO {LockTable} (id, owner) VALUES (?, ?) IF NOT EXISTS USING TTL ?", LockId, owner, Lifetime ).ConfigureAwait( false );

            // The driver repeats a request whose response got lost, and the first one may have worked.
            if ( !Applied( row ) && row.GetValue<string>( "owner" ) != owner )
                throw new MigrationLockUnavailableException( $"The lock `{LockTable}` is unavailable." );
        }
        catch ( DriverException ex ) when ( ex is not QueryValidationException )
        {
            _logger.LogError( ex, "{action} unable to create database lock", nameof( CreateLockAsync ) );

            // A request that timed out may still have taken the lock.
            await TryReleaseAsync().ConfigureAwait( false );
            throw new MigrationLockUnavailableException( $"The lock `{LockTable}` is unavailable.", ex );
        }

        return new RenewingLock( _options.LockMaxLifetime, _ => RenewLockAsync( owner ), () => ReleaseLock( owner ), _logger );

        async Task TryReleaseAsync()
        {
            try
            {
                await DeleteLockAsync( owner ).ConfigureAwait( false );
            }
            catch ( DriverException )
            {
                // It expires.
            }
        }
    }

    private int Lifetime => (int) Math.Max( 1, Math.Ceiling( _options.LockMaxLifetime.TotalSeconds ) );

    private async Task<bool> RenewLockAsync( string owner ) =>
        Applied( await ExecuteAsync( $"UPDATE {LockTable} USING TTL ? SET owner = ? WHERE id = ? IF owner = ?", Lifetime, owner, LockId, owner ).ConfigureAwait( false ) );

    private Task DeleteLockAsync( string owner ) =>
        ExecuteAsync( $"DELETE FROM {LockTable} WHERE id = ? IF owner = ?", LockId, owner );

    private void ReleaseLock( string owner )
    {
        _logger.LogInformation( "{action} disposing lock", nameof( CreateLockAsync ) );

        try
        {
            Task.Run( () => DeleteLockAsync( owner ) ).GetAwaiter().GetResult();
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

        return await ExecuteAsync( $"SELECT record_id FROM {LedgerTable} WHERE record_id = ?", recordId ).ConfigureAwait( false ) != null;
    }

    public async Task<MigrationRecord> ReadAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ReadAsync ), recordId );

        var row = await ExecuteAsync( $"SELECT record_id, run_on, checksum, kind, replaces FROM {LedgerTable} WHERE record_id = ?", recordId ).ConfigureAwait( false );

        if ( row == null )
            return null;

        var record = new MigrationRecord
        {
            Id = row.GetValue<string>( "record_id" ),
            RunOn = row.GetValue<DateTimeOffset>( "run_on" ),
            Checksum = row.GetValue<string>( "checksum" ),
            Kind = (MigrationRecordKind) row.GetValue<int>( "kind" ),
            Replaces = Replaces( row )
        };

        record.EnsureLedgerIntegrity();
        return record;
    }

    public Task DeleteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( DeleteAsync ), recordId );

        return ExecuteAsync( $"DELETE FROM {LedgerTable} WHERE record_id = ? IF EXISTS", recordId );
    }

    public Task WriteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( WriteAsync ), recordId );

        return WriteAsync( new MigrationRecord { Id = recordId, RunOn = DateTimeOffset.UtcNow } );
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

        var replaces = record.Replaces ?? [];

        while ( true )
        {
            cancellationToken.ThrowIfCancellationRequested();

            var inserted = await ExecuteAsync(
                $"INSERT INTO {LedgerTable} (record_id, run_on, checksum, kind, replaces) VALUES (?, ?, ?, ?, ?) IF NOT EXISTS",
                record.Id, record.RunOn, record.Checksum, (int) record.Kind, replaces ).ConfigureAwait( false );

            if ( Applied( inserted ) )
                return WriteOutcome.Created;

            if ( precondition == WritePrecondition.MustNotExist )
                return string.Equals( inserted.GetValue<string>( "checksum" ), record.Checksum, StringComparison.Ordinal )
                    ? WriteOutcome.AlreadyExistsBenign
                    : WriteOutcome.PreconditionFailed;

            var updated = await ExecuteAsync(
                $"UPDATE {LedgerTable} SET run_on = ?, checksum = ?, kind = ?, replaces = ? WHERE record_id = ? IF EXISTS",
                record.RunOn, record.Checksum, (int) record.Kind, replaces, record.Id ).ConfigureAwait( false );

            if ( Applied( updated ) )
                return WriteOutcome.Created;

            // The row went away between the two statements.
        }
    }

    public async Task<ReadOnlyIdSet> IntersectWithAppliedAsync(
        IEnumerable<string> candidateIds,
        CancellationToken cancellationToken = default )
    {
        if ( candidateIds == null )
            throw new ArgumentNullException( nameof( candidateIds ) );

        // CONTRACT (ADR-0027): existence by id, whatever the kind. The interruption pre-scan
        // looks up InProgress sentinels through this method.
        var found = new HashSet<string>( candidateIds, StringComparer.Ordinal );

        if ( found.Count > 0 )
            found.IntersectWith( (await ReadLedgerAsync().ConfigureAwait( false )).Select( row => row.GetValue<string>( "record_id" ) ) );

        return found;
    }

    public async Task<ReadOnlyIdSet> ReadRecordIdsAsync( CancellationToken cancellationToken = default ) =>
        new HashSet<string>( (await ReadLedgerAsync().ConfigureAwait( false )).Select( row => row.GetValue<string>( "record_id" ) ), StringComparer.Ordinal );

    public async Task<ReadOnlyVersionSet> IntersectWithSquashedAsync(
        IEnumerable<long> versions,
        CancellationToken cancellationToken = default )
    {
        if ( versions == null )
            throw new ArgumentNullException( nameof( versions ) );

        // Transitive squash satisfaction (ADR-0019 A6): a version that a Squash row replaces
        // counts as applied, although it has no row of its own.
        var covered = new HashSet<long>( versions );

        if ( covered.Count > 0 )
            covered.IntersectWith( (await ReadLedgerAsync().ConfigureAwait( false ))
                .Where( row => row.GetValue<int>( "kind" ) == (int) MigrationRecordKind.Squash )
                .SelectMany( Replaces ) );

        return covered;
    }

    // A ledger has one row per migration, so reading all of it is cheaper than one request per id.
    private async Task<List<Row>> ReadLedgerAsync() =>
        (await _session.ExecuteAsync( Statement( $"SELECT record_id, kind, replaces FROM {LedgerTable}" ) ).ConfigureAwait( false )).ToList();

    private async Task<Row> ExecuteAsync( string statement, params object[] values ) =>
        (await _session.ExecuteAsync( Statement( statement, values ) ).ConfigureAwait( false )).FirstOrDefault();

    // A quorum on both sides makes every read see the last write. Each statement can be repeated,
    // because its condition tells whether it already ran.
    private static IStatement Statement( string statement, params object[] values ) =>
        new SimpleStatement( statement, values )
            .SetConsistencyLevel( ConsistencyLevel.Quorum )
            .SetSerialConsistencyLevel( ConsistencyLevel.Serial )
            .SetIdempotence( true );

    private static bool Applied( Row row ) => row.GetValue<bool>( "[applied]" );

    private static long[] Replaces( Row row ) => row.GetValue<long[]>( "replaces" ) ?? [];

    private static string Quote( string name ) => $"\"{name.Replace( "\"", "\"\"" )}\"";
}
