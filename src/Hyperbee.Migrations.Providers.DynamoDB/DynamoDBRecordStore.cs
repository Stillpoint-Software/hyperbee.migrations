using System.Globalization;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.DynamoDB;

// Not an ITransactionalRecordStore: DynamoDB transactions cover items, not tables, so they
// could not undo a migration. The runner uses the Tier-1 sentinel (ADR-0027) instead.
internal class DynamoDBRecordStore : IMigrationRecordStore
{
    private const int MaxKeysPerBatch = 100;

    private readonly IAmazonDynamoDB _client;
    private readonly DynamoDBMigrationOptions _options;
    private readonly ILogger<DynamoDBRecordStore> _logger;

    public DynamoDBRecordStore( IAmazonDynamoDB client, DynamoDBMigrationOptions options, ILogger<DynamoDBRecordStore> logger )
    {
        _client = client ?? throw new ArgumentNullException( nameof( client ) );
        _options = options ?? throw new ArgumentNullException( nameof( options ) );
        _logger = logger;
    }

    public async Task InitializeAsync( CancellationToken cancellationToken = default )
    {
        _logger.LogDebug( "Running {action}", nameof( InitializeAsync ) );

        if ( await _client.FindTableAsync( _options.TableName, cancellationToken ).ConfigureAwait( false ) == null )
        {
            try
            {
                await _client.CreateTableAsync( new CreateTableRequest
                {
                    TableName = _options.TableName,
                    AttributeDefinitions = [new AttributeDefinition( Field.Id, ScalarAttributeType.S )],
                    KeySchema = [new KeySchemaElement( Field.Id, KeyType.HASH )],
                    BillingMode = BillingMode.PAY_PER_REQUEST
                }, cancellationToken ).ConfigureAwait( false );
            }
            catch ( ResourceInUseException )
            {
                // Another runner that started at the same time created it.
            }
        }

        await _client.WaitForActiveAsync( _options.TableName, cancellationToken ).ConfigureAwait( false );
    }

    public async Task<IDisposable> CreateLockAsync()
    {
        _logger.LogDebug( "Running {action}", nameof( CreateLockAsync ) );

        // Renewal and release are scoped to this token, so a runner that lost its lock cannot
        // touch the item of the runner that took over.
        var owner = Guid.NewGuid().ToString( "N" );

        try
        {
            // The check and the write are one operation, so exactly one of several runners
            // succeeds. The owner is accepted too, because the client repeats a request whose
            // response got lost, and the first one may have worked.
            //
            // DynamoDB has no server clock to compare with, so times are the runner's.
            var response = await _client.PutItemAsync( new PutItemRequest
            {
                TableName = _options.TableName,
                Item = new Dictionary<string, AttributeValue>
                {
                    [Field.Id] = new( _options.LockName ),
                    [Field.Owner] = new( owner ),
                    [Field.LockedOn] = new( Timestamp( DateTimeOffset.UtcNow ) ),
                    [Field.ReleaseOn] = ReleaseOn()
                },
                ConditionExpression = "attribute_not_exists(#id) OR #release < :now OR #owner = :owner",
                ExpressionAttributeNames = new Dictionary<string, string> { ["#id"] = Field.Id, ["#release"] = Field.ReleaseOn, ["#owner"] = Field.Owner },
                ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":now"] = Number( DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() ), [":owner"] = new( owner ) },
                ReturnValues = ReturnValue.ALL_OLD
            } ).ConfigureAwait( false );

            if ( response.Attributes is { Count: > 0 } previous && previous[Field.Owner].S != owner )
                _logger.LogWarning( "{action} Lock expired, taking it over", nameof( CreateLockAsync ) );
        }
        catch ( ConditionalCheckFailedException )
        {
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable." );
        }
        catch ( Exception ex )
        {
            _logger.LogError( ex, "{action} unable to create database lock", nameof( CreateLockAsync ) );
            throw new MigrationLockUnavailableException( $"The lock `{_options.LockName}` is unavailable.", ex );
        }

        return new RenewingLock( _options.LockMaxLifetime, stop => RenewLockAsync( owner, stop ), () => ReleaseLock( owner ), _logger );
    }

    private AttributeValue ReleaseOn() => Number( (DateTimeOffset.UtcNow + _options.LockMaxLifetime).ToUnixTimeMilliseconds() );

    private async Task<bool> RenewLockAsync( string owner, CancellationToken cancellationToken )
    {
        try
        {
            await _client.UpdateItemAsync( new UpdateItemRequest
            {
                TableName = _options.TableName,
                Key = Key( _options.LockName ),
                UpdateExpression = "SET #release = :release",
                ConditionExpression = "#owner = :owner",
                ExpressionAttributeNames = new Dictionary<string, string> { ["#release"] = Field.ReleaseOn, ["#owner"] = Field.Owner },
                ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":release"] = ReleaseOn(), [":owner"] = new( owner ) }
            }, cancellationToken ).ConfigureAwait( false );
            return true;
        }
        catch ( ConditionalCheckFailedException )
        {
            return false;
        }
    }

    private void ReleaseLock( string owner )
    {
        _logger.LogInformation( "{action} disposing lock", nameof( CreateLockAsync ) );

        try
        {
            // The client has no synchronous methods on every target.
            Task.Run( () => _client.DeleteItemAsync( new DeleteItemRequest
            {
                TableName = _options.TableName,
                Key = Key( _options.LockName ),
                ConditionExpression = "#owner = :owner",
                ExpressionAttributeNames = new Dictionary<string, string> { ["#owner"] = Field.Owner },
                ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":owner"] = new( owner ) }
            } ) ).GetAwaiter().GetResult();
        }
        catch ( ConditionalCheckFailedException )
        {
            // Already released, or another runner holds it.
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

        return await GetItemAsync( recordId ).ConfigureAwait( false ) != null;
    }

    public async Task<MigrationRecord> ReadAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( ReadAsync ), recordId );

        if ( await GetItemAsync( recordId ).ConfigureAwait( false ) is not { } item )
            return null;

        var record = new MigrationRecord
        {
            Id = item[Field.Id].S,
            RunOn = DateTimeOffset.Parse( item[Field.RunOn].S, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind ),
            Checksum = item.TryGetValue( Field.Checksum, out var checksum ) ? checksum.S : null,
            Kind = (MigrationRecordKind) byte.Parse( item[Field.Kind].N, CultureInfo.InvariantCulture ),
            Replaces = Replaces( item )
        };

        record.EnsureLedgerIntegrity();
        return record;
    }

    private async Task<Dictionary<string, AttributeValue>> GetItemAsync( string recordId )
    {
        var response = await _client.GetItemAsync( new GetItemRequest
        {
            TableName = _options.TableName,
            Key = Key( recordId ),
            ConsistentRead = true
        } ).ConfigureAwait( false );

        return response.Item is { Count: > 0 } item ? item : null;
    }

    public Task DeleteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( DeleteAsync ), recordId );

        return _client.DeleteItemAsync( new DeleteItemRequest { TableName = _options.TableName, Key = Key( recordId ) } );
    }

    public Task WriteAsync( string recordId )
    {
        _logger.LogDebug( "Running {action} with `{recordId}`", nameof( WriteAsync ), recordId );

        return PutAsync( new MigrationRecord { Id = recordId, RunOn = DateTimeOffset.UtcNow }, mustNotExist: true, default );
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
            await PutAsync( record, precondition == WritePrecondition.MustNotExist, cancellationToken ).ConfigureAwait( false );
            return WriteOutcome.Created;
        }
        catch ( ConditionalCheckFailedException )
        {
            var existing = await ReadAsync( record.Id ).ConfigureAwait( false );

            return existing != null && string.Equals( existing.Checksum, record.Checksum, StringComparison.Ordinal )
                ? WriteOutcome.AlreadyExistsBenign
                : WriteOutcome.PreconditionFailed;
        }
    }

    private Task PutAsync( MigrationRecord record, bool mustNotExist, CancellationToken cancellationToken )
    {
        var item = Key( record.Id );
        item[Field.RunOn] = new( Timestamp( record.RunOn ) );
        item[Field.Kind] = Number( (byte) record.Kind );

        if ( record.Checksum != null )
            item[Field.Checksum] = new( record.Checksum );

        // A number set cannot be empty.
        if ( record.Replaces is { Length: > 0 } )
            item[Field.Replaces] = new() { NS = record.Replaces.Distinct().Select( v => v.ToString( CultureInfo.InvariantCulture ) ).ToList() };

        var request = new PutItemRequest { TableName = _options.TableName, Item = item };

        if ( mustNotExist )
        {
            request.ConditionExpression = "attribute_not_exists(#id)";
            request.ExpressionAttributeNames = new Dictionary<string, string> { ["#id"] = Field.Id };
        }

        return _client.PutItemAsync( request, cancellationToken );
    }

    public async Task<ReadOnlyIdSet> IntersectWithAppliedAsync(
        IEnumerable<string> candidateIds,
        CancellationToken cancellationToken = default )
    {
        if ( candidateIds == null )
            throw new ArgumentNullException( nameof( candidateIds ) );

        // CONTRACT (ADR-0027): existence by id, whatever the kind. The interruption pre-scan
        // looks up InProgress sentinels through this method.
        var ids = candidateIds.Distinct( StringComparer.Ordinal ).ToArray();
        var found = new HashSet<string>( StringComparer.Ordinal );

        for ( var start = 0; start < ids.Length; start += MaxKeysPerBatch )
        {
            var pending = new Dictionary<string, KeysAndAttributes>
            {
                [_options.TableName] = new()
                {
                    ConsistentRead = true,
                    ProjectionExpression = Field.Id,
                    Keys = ids.Skip( start ).Take( MaxKeysPerBatch ).Select( Key ).ToList()
                }
            };

            // DynamoDB may answer for only some of the keys and return the rest.
            for ( var attempt = 0; pending is { Count: > 0 }; attempt++ )
            {
                if ( attempt > 0 )
                    await Task.Delay( Math.Min( 5000, 50 << Math.Min( attempt, 7 ) ), cancellationToken ).ConfigureAwait( false );

                var response = await _client.BatchGetItemAsync( new BatchGetItemRequest { RequestItems = pending }, cancellationToken ).ConfigureAwait( false );

                foreach ( var item in response.Responses?.Values.SelectMany( items => items ) ?? [] )
                    found.Add( item[Field.Id].S );

                pending = response.UnprocessedKeys;
            }
        }

        return found;
    }

    public async Task<ReadOnlyIdSet> ReadRecordIdsAsync( CancellationToken cancellationToken = default ) =>
        new HashSet<string>( (await ScanAsync( new ScanRequest { ProjectionExpression = Field.Id }, cancellationToken ).ConfigureAwait( false )).Select( item => item[Field.Id].S ), StringComparer.Ordinal );

    public async Task<ReadOnlyVersionSet> IntersectWithSquashedAsync(
        IEnumerable<long> versions,
        CancellationToken cancellationToken = default )
    {
        if ( versions == null )
            throw new ArgumentNullException( nameof( versions ) );

        // Transitive squash satisfaction (ADR-0019 A6): a version that a Squash row replaces
        // counts as applied, although it has no row of its own.
        var wanted = new HashSet<long>( versions );

        if ( wanted.Count == 0 )
            return wanted;

        var squashes = await ScanAsync( new ScanRequest
        {
            FilterExpression = "#kind = :squash",
            ExpressionAttributeNames = new Dictionary<string, string> { ["#kind"] = Field.Kind },
            ExpressionAttributeValues = new Dictionary<string, AttributeValue> { [":squash"] = Number( (byte) MigrationRecordKind.Squash ) }
        }, cancellationToken ).ConfigureAwait( false );

        wanted.IntersectWith( squashes.SelectMany( Replaces ) );
        return wanted;
    }

    private async Task<List<Dictionary<string, AttributeValue>>> ScanAsync( ScanRequest request, CancellationToken cancellationToken )
    {
        request.TableName = _options.TableName;
        request.ConsistentRead = true;
        var items = new List<Dictionary<string, AttributeValue>>();

        do
        {
            var page = await _client.ScanAsync( request, cancellationToken ).ConfigureAwait( false );
            items.AddRange( page.Items ?? [] );
            request.ExclusiveStartKey = page.LastEvaluatedKey;
        } while ( request.ExclusiveStartKey is { Count: > 0 } );

        return items;
    }

    private static Dictionary<string, AttributeValue> Key( string id ) => new() { [Field.Id] = new( id ) };

    private static AttributeValue Number( long value ) => new() { N = value.ToString( CultureInfo.InvariantCulture ) };

    private static string Timestamp( DateTimeOffset value ) => value.ToUniversalTime().ToString( "O", CultureInfo.InvariantCulture );

    private static long[] Replaces( Dictionary<string, AttributeValue> item ) =>
        item.TryGetValue( Field.Replaces, out var replaces )
            ? replaces.NS.Select( v => long.Parse( v, CultureInfo.InvariantCulture ) ).OrderBy( v => v ).ToArray()
            : [];

    private static class Field
    {
        public const string Id = "record_id";
        public const string RunOn = "run_on";
        public const string Checksum = "checksum";
        public const string Kind = "kind";
        public const string Replaces = "replaces";
        public const string Owner = "owner";
        public const string LockedOn = "locked_on";
        public const string ReleaseOn = "release_on";
    }
}
