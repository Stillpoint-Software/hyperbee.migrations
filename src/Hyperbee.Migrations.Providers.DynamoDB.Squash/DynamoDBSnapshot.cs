using System.Text.Json;
using System.Text.Json.Nodes;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;

namespace Hyperbee.Migrations.Providers.DynamoDB.Squash;

/// <summary>What a squash has to reproduce for one table.</summary>
/// <param name="Definition">The parameters of the <c>CreateTable</c> call that makes the table.</param>
/// <param name="TimeToLive">The attribute that items expire by, or <c>null</c>.</param>
/// <param name="Items">The number of items. Never emitted; it shows that migrations wrote data.</param>
internal sealed record DynamoDBTableSnapshot( JsonObject Definition, string TimeToLive, long Items );

// Reads the tables of a scratch database into one fixed form, so that the same tables always
// give the same text.
internal static class DynamoDBSnapshot
{
    // Settings that DescribeTable returns on DynamoDB Local.
    private static readonly string[] Reported =
    [
        "TableName", "AttributeDefinitions", "KeySchema", "BillingMode", "ProvisionedThroughput", "OnDemandThroughput",
        "GlobalSecondaryIndexes", "GlobalSecondaryIndexUpdates", "LocalSecondaryIndexes", "StreamSpecification", "DeletionProtectionEnabled"
    ];

    // Settings that DynamoDB Local accepts and forgets. They come from the requests.
    private static readonly string[] Forgotten = ["SSESpecification", "TableClass", "WarmThroughput", "Tags", "ResourcePolicy"];

    public static async Task<SortedDictionary<string, DynamoDBTableSnapshot>> ReadAsync(
        IAmazonDynamoDB client,
        IReadOnlyList<AmazonDynamoDBRequest> requests,
        string ledgerTable,
        CancellationToken cancellationToken )
    {
        var forgotten = ForgottenSettings( requests, ledgerTable );
        var tables = new SortedDictionary<string, DynamoDBTableSnapshot>( StringComparer.Ordinal );
        var names = new ListTablesRequest();

        do
        {
            var page = await client.ListTablesAsync( names, cancellationToken ).ConfigureAwait( false );

            foreach ( var name in (page.TableNames ?? []).Where( name => name != ledgerTable ) )
            {
                var table = (await client.DescribeTableAsync( name, cancellationToken ).ConfigureAwait( false )).Table;
                var expiry = (await client.DescribeTimeToLiveAsync( name, cancellationToken ).ConfigureAwait( false )).TimeToLiveDescription;

                tables[name] = new DynamoDBTableSnapshot(
                    Definition( table, forgotten.TryGetValue( name, out var settings ) ? settings : [] ),
                    expiry?.TimeToLiveStatus == TimeToLiveStatus.ENABLED || expiry?.TimeToLiveStatus == TimeToLiveStatus.ENABLING ? expiry.AttributeName : null,
                    await CountAsync( client, name, cancellationToken ).ConfigureAwait( false ) );
            }

            names.ExclusiveStartTableName = page.LastEvaluatedTableName;
        } while ( !string.IsNullOrEmpty( names.ExclusiveStartTableName ) );

        return tables;
    }

    internal static Dictionary<string, JsonObject> ForgottenSettings( IReadOnlyList<AmazonDynamoDBRequest> requests, string ledgerTable )
    {
        var tables = new Dictionary<string, JsonObject>( StringComparer.Ordinal );

        foreach ( var request in requests )
        {
            var parameters = ToJson( request );
            var name = TableName( (string) parameters["TableName"] );

            if ( name == ledgerTable )
                continue;

            if ( request is not UpdateTableRequest || !tables.ContainsKey( name ) )
                tables[name] = [];

            if ( request is DeleteTableRequest )
                continue;

            foreach ( var (setting, value) in parameters.ToArray() )
            {
                if ( Forgotten.Contains( setting ) )
                    Set( tables[name], setting, value.DeepClone() );
                else if ( !Reported.Contains( setting ) )
                    throw Unsupported( name, setting );
            }

            // The settings of an index are reported, apart from this one.
            var indexes = (parameters["GlobalSecondaryIndexes"]?.AsArray() ?? [])
                .Concat( (parameters["GlobalSecondaryIndexUpdates"]?.AsArray() ?? []).SelectMany( update => update.AsObject().Select( change => change.Value ) ) );

            if ( indexes.Any( index => index["WarmThroughput"] != null ) )
                throw Unsupported( name, "WarmThroughput of an index" );
        }

        return tables;
    }

    private static MigrationException Unsupported( string table, string setting ) => new(
        $"A migration sets {setting} on the table `{table}`. The scratch database does not support it, " +
        "so a squash would lose it. Leave that migration out of the range." );

    // A setting at its default is the same as none.
    private static void Set( JsonObject settings, string name, JsonNode value )
    {
        var isDefault = name switch
        {
            "SSESpecification" => value["Enabled"]?.GetValue<bool>() != true,
            "TableClass" => value.GetValue<string>() == TableClass.STANDARD.Value,
            "Tags" => value.AsArray().Count == 0,
            _ => false
        };

        if ( isDefault )
            settings.Remove( name );
        else
            settings[name] = name == "Tags" ? Sorted( value, "Key" ) : value;
    }

    // The API takes an ARN wherever it takes a name.
    private static string TableName( string nameOrArn ) =>
        nameOrArn.StartsWith( "arn:", StringComparison.Ordinal ) ? nameOrArn[(nameOrArn.IndexOf( ":table/", StringComparison.Ordinal ) + 7)..].Split( '/' )[0] : nameOrArn;

    internal static JsonObject Definition( TableDescription table, JsonObject forgotten )
    {
        var onDemand = table.BillingModeSummary?.BillingMode == BillingMode.PAY_PER_REQUEST;
        var globalIndexes = table.GlobalSecondaryIndexes ?? [];
        var localIndexes = table.LocalSecondaryIndexes ?? [];

        // CreateTable rejects a definition that no key uses, and DescribeTable can return one
        // after an index is removed.
        var keys = new HashSet<string>( table.KeySchema
            .Concat( globalIndexes.SelectMany( index => index.KeySchema ) )
            .Concat( localIndexes.SelectMany( index => index.KeySchema ) )
            .Select( key => key.AttributeName ) );

        var request = new CreateTableRequest
        {
            AttributeDefinitions = table.AttributeDefinitions
                .Where( attribute => keys.Contains( attribute.AttributeName ) )
                .OrderBy( attribute => attribute.AttributeName, StringComparer.Ordinal )
                .ToList(),
            KeySchema = table.KeySchema,
            BillingMode = onDemand ? BillingMode.PAY_PER_REQUEST : BillingMode.PROVISIONED,
            ProvisionedThroughput = onDemand ? null : Throughput( table.ProvisionedThroughput ),
            OnDemandThroughput = onDemand ? Limits( table.OnDemandThroughput ) : null,
            LocalSecondaryIndexes = OrNull( localIndexes
                .OrderBy( index => index.IndexName, StringComparer.Ordinal )
                .Select( index => new LocalSecondaryIndex
                {
                    IndexName = index.IndexName,
                    KeySchema = index.KeySchema,
                    Projection = Projection( index.Projection )
                } ) ),
            GlobalSecondaryIndexes = OrNull( globalIndexes
                .OrderBy( index => index.IndexName, StringComparer.Ordinal )
                .Select( index => new GlobalSecondaryIndex
                {
                    IndexName = index.IndexName,
                    KeySchema = index.KeySchema,
                    Projection = Projection( index.Projection ),
                    ProvisionedThroughput = onDemand ? null : Throughput( index.ProvisionedThroughput ),
                    OnDemandThroughput = onDemand ? Limits( index.OnDemandThroughput ) : null
                } ) ),
            StreamSpecification = table.StreamSpecification?.StreamEnabled == true ? table.StreamSpecification : null,
            DeletionProtectionEnabled = table.DeletionProtectionEnabled == true ? true : null
        };

        var definition = ToJson( request );

        foreach ( var (setting, value) in forgotten.OrderBy( setting => setting.Key, StringComparer.Ordinal ).ToArray() )
            definition[setting] = value.DeepClone();

        return definition;
    }

    private static List<T> OrNull<T>( IEnumerable<T> items ) => items.ToList() is { Count: > 0 } list ? list : null;

    private static ProvisionedThroughput Throughput( ProvisionedThroughputDescription throughput ) =>
        new() { ReadCapacityUnits = throughput.ReadCapacityUnits, WriteCapacityUnits = throughput.WriteCapacityUnits };

    // -1 is reported for a limit that is not set.
    private static OnDemandThroughput Limits( OnDemandThroughput limits )
    {
        var read = limits?.MaxReadRequestUnits is > 0 ? limits.MaxReadRequestUnits : null;
        var write = limits?.MaxWriteRequestUnits is > 0 ? limits.MaxWriteRequestUnits : null;

        return read == null && write == null ? null : new OnDemandThroughput { MaxReadRequestUnits = read, MaxWriteRequestUnits = write };
    }

    private static Projection Projection( Projection projection ) => new()
    {
        ProjectionType = projection.ProjectionType,
        NonKeyAttributes = OrNull( (projection.NonKeyAttributes ?? []).OrderBy( name => name, StringComparer.Ordinal ) )
    };

    private static JsonArray Sorted( JsonNode array, string key ) =>
        new( array.AsArray().OrderBy( item => (string) item[key], StringComparer.Ordinal ).Select( item => item.DeepClone() ).ToArray() );

    // Serialized as the declared type: the base class of the requests has members of its own.
    internal static JsonObject ToJson( object value )
    {
        var json = JsonSerializer.SerializeToNode( value, value.GetType(), DynamoDBJson.Options ).AsObject();

        // The SDK can return a list as empty that was never set.
        foreach ( var (name, member) in json.ToArray() )
        {
            if ( member is JsonArray { Count: 0 } )
                json.Remove( name );
        }

        return json;
    }

    private static async Task<long> CountAsync( IAmazonDynamoDB client, string table, CancellationToken cancellationToken )
    {
        var request = new ScanRequest { TableName = table, Select = Select.COUNT };
        var count = 0L;

        do
        {
            var page = await client.ScanAsync( request, cancellationToken ).ConfigureAwait( false );
            count += page.Count ?? 0;
            request.ExclusiveStartKey = page.LastEvaluatedKey;
        } while ( request.ExclusiveStartKey is { Count: > 0 } );

        return count;
    }
}
