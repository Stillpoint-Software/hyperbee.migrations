using System.Text;
using System.Text.Json.Nodes;

namespace Hyperbee.Migrations.Providers.DynamoDB.Squash;

// Writes the .pql script that takes one snapshot to another.
internal static class DynamoDBSquashScript
{
    public static string Difference(
        IReadOnlyDictionary<string, DynamoDBTableSnapshot> before,
        IReadOnlyDictionary<string, DynamoDBTableSnapshot> after )
    {
        var script = new StringBuilder();

        foreach ( var (name, table) in before.Where( table => !after.ContainsKey( table.Key ) ).OrderBy( table => table.Key, StringComparer.Ordinal ) )
        {
            if ( table.Definition["DeletionProtectionEnabled"] != null )
                Append( "UPDATE TABLE", name, new JsonObject { ["DeletionProtectionEnabled"] = false } );

            Append( "DROP TABLE", name, null );
        }

        foreach ( var (name, table) in after.OrderBy( table => table.Key, StringComparer.Ordinal ) )
        {
            if ( before.TryGetValue( name, out var old ) )
            {
                foreach ( var change in Changes( name, old.Definition, table.Definition ) )
                    Append( "UPDATE TABLE", name, change );
            }
            else
            {
                Append( "CREATE TABLE", name, table.Definition );
            }

            if ( old?.TimeToLive == table.TimeToLive )
                continue;

            // DynamoDB allows one change an hour, so replacing the attribute cannot be a script.
            if ( old?.TimeToLive != null && table.TimeToLive != null )
                throw Refused( name, "the time to live attribute" );

            Append( "UPDATE TIME TO LIVE", name, new JsonObject
            {
                ["AttributeName"] = table.TimeToLive ?? old.TimeToLive,
                ["Enabled"] = table.TimeToLive != null
            } );
        }

        return script.ToString();

        void Append( string verb, string name, JsonObject parameters )
        {
            script.Append( verb ).Append( ' ' ).Append( name );

            if ( parameters != null )
                script.Append( ' ' ).Append( parameters.ToJsonString( DynamoDBJson.Options ).Replace( "\r\n", "\n" ) );

            script.Append( ";\n\n" );
        }
    }

    /// <summary>Everything a squash has to reproduce, as text to compare.</summary>
    public static string Render( IReadOnlyDictionary<string, DynamoDBTableSnapshot> tables ) =>
        Difference( new Dictionary<string, DynamoDBTableSnapshot>(), tables );

    // One UpdateTable call takes one kind of change, and one index created or removed.
    private static IEnumerable<JsonObject> Changes( string name, JsonObject before, JsonObject after )
    {
        foreach ( var setting in new[] { "KeySchema", "LocalSecondaryIndexes", "Tags", "ResourcePolicy" } )
        {
            if ( !Same( before[setting], after[setting] ) )
                throw Refused( name, setting );
        }

        foreach ( var attribute in KeyAttributes( before ).Where( attribute => AttributeType( before, attribute ) != AttributeType( after, attribute ) ) )
            throw Refused( name, $"the type of the key attribute `{attribute}`" );

        var oldIndexes = Indexes( before );
        var newIndexes = Indexes( after );
        var kept = newIndexes.Keys.Where( index => oldIndexes.ContainsKey( index ) && SameIndex( index ) ).ToArray();

        foreach ( var index in oldIndexes.Keys.Except( kept ) )
            yield return IndexUpdate( "Delete", new JsonObject { ["IndexName"] = index } );

        foreach ( var change in ThroughputChanges( before, after, oldIndexes, newIndexes, kept ) )
            yield return change;

        // The view type of a stream can only be set when the stream is turned on.
        if ( !Same( before["StreamSpecification"], after["StreamSpecification"] ) )
        {
            if ( before["StreamSpecification"] != null )
                yield return Setting( "StreamSpecification", new JsonObject { ["StreamEnabled"] = false } );

            if ( after["StreamSpecification"] != null )
                yield return Setting( "StreamSpecification", after["StreamSpecification"] );
        }

        if ( !Same( before["SSESpecification"], after["SSESpecification"] ) )
            yield return Setting( "SSESpecification", after["SSESpecification"] ?? new JsonObject { ["Enabled"] = false } );

        if ( !Same( before["TableClass"], after["TableClass"] ) )
            yield return Setting( "TableClass", after["TableClass"] ?? "STANDARD" );

        if ( !Same( before["DeletionProtectionEnabled"], after["DeletionProtectionEnabled"] ) )
            yield return Setting( "DeletionProtectionEnabled", after["DeletionProtectionEnabled"] ?? false );

        // It can only be raised, so there is no such thing as removing it.
        if ( !Same( before["WarmThroughput"], after["WarmThroughput"] ) )
            yield return Setting( "WarmThroughput", after["WarmThroughput"] );

        foreach ( var index in newIndexes.Keys.Except( kept ) )
        {
            var definitions = newIndexes[index]["KeySchema"].AsArray()
                .Select( key => (string) key["AttributeName"] )
                .Distinct()
                .Select( attribute => after["AttributeDefinitions"].AsArray().Single( definition => (string) definition["AttributeName"] == attribute ).DeepClone() )
                .ToArray();

            var update = IndexUpdate( "Create", newIndexes[index] );
            update.Insert( 0, "AttributeDefinitions", new JsonArray( definitions ) );
            yield return update;
        }

        bool SameIndex( string index ) =>
            Same( oldIndexes[index]["KeySchema"], newIndexes[index]["KeySchema"] )
            && Same( oldIndexes[index]["Projection"], newIndexes[index]["Projection"] )
            && oldIndexes[index]["KeySchema"].AsArray().Select( key => (string) key["AttributeName"] )
                .All( attribute => AttributeType( before, attribute ) == AttributeType( after, attribute ) );
    }

    private static IEnumerable<JsonObject> ThroughputChanges(
        JsonObject before,
        JsonObject after,
        Dictionary<string, JsonObject> oldIndexes,
        Dictionary<string, JsonObject> newIndexes,
        string[] kept )
    {
        // DynamoDB rejects a value that is the one it already has, unless the mode changes.
        var modeChanges = !Same( before["BillingMode"], after["BillingMode"] );
        var provisioned = new JsonObject();

        if ( modeChanges )
            provisioned["BillingMode"] = after["BillingMode"].DeepClone();

        if ( after["ProvisionedThroughput"] is { } throughput && !Same( before["ProvisionedThroughput"], throughput ) )
            provisioned["ProvisionedThroughput"] = throughput.DeepClone();

        AddIndexes( provisioned, "ProvisionedThroughput" );

        if ( provisioned.Count > 0 )
            yield return provisioned;

        var onDemand = new JsonObject();

        if ( Limits( before, after ) is { } limits )
            onDemand["OnDemandThroughput"] = limits;

        AddIndexes( onDemand, "OnDemandThroughput" );

        if ( onDemand.Count > 0 )
            yield return onDemand;

        void AddIndexes( JsonObject change, string setting )
        {
            var updates = new JsonArray();

            foreach ( var index in kept )
            {
                var value = setting == "OnDemandThroughput"
                    ? Limits( oldIndexes[index], newIndexes[index] )
                    : Same( oldIndexes[index][setting], newIndexes[index][setting] ) ? null : newIndexes[index][setting]?.DeepClone();

                if ( value != null )
                    updates.Add( new JsonObject { ["Update"] = new JsonObject { ["IndexName"] = index, [setting] = value } } );
            }

            if ( updates.Count > 0 )
                change["GlobalSecondaryIndexUpdates"] = updates;
        }

        // -1 removes a limit. A table that leaves on-demand mode loses its limits by itself.
        JsonNode Limits( JsonObject old, JsonObject changed ) =>
            (string) after["BillingMode"] != "PAY_PER_REQUEST" || Same( old["OnDemandThroughput"], changed["OnDemandThroughput"] )
                ? null
                : new JsonObject
                {
                    ["MaxReadRequestUnits"] = changed["OnDemandThroughput"]?["MaxReadRequestUnits"]?.DeepClone() ?? -1,
                    ["MaxWriteRequestUnits"] = changed["OnDemandThroughput"]?["MaxWriteRequestUnits"]?.DeepClone() ?? -1
                };
    }

    private static MigrationException Refused( string table, string setting ) => new(
        $"The squashed range changes {setting} of the table `{table}`, which an earlier migration created. DynamoDB cannot do " +
        "that in place. Start the range at or before the migration that creates the table." );

    private static JsonObject Setting( string name, JsonNode value ) => new() { [name] = value?.DeepClone() };

    private static JsonObject IndexUpdate( string action, JsonObject index ) =>
        new() { ["GlobalSecondaryIndexUpdates"] = new JsonArray( new JsonObject { [action] = index.DeepClone() } ) };

    private static Dictionary<string, JsonObject> Indexes( JsonObject table ) =>
        (table["GlobalSecondaryIndexes"]?.AsArray() ?? []).ToDictionary( index => (string) index["IndexName"], index => index.AsObject() );

    private static IEnumerable<string> KeyAttributes( JsonObject table ) =>
        table["KeySchema"].AsArray()
            .Concat( (table["LocalSecondaryIndexes"]?.AsArray() ?? []).SelectMany( index => index["KeySchema"].AsArray() ) )
            .Select( key => (string) key["AttributeName"] );

    private static string AttributeType( JsonObject table, string attribute ) =>
        (string) table["AttributeDefinitions"].AsArray().FirstOrDefault( definition => (string) definition["AttributeName"] == attribute )?["AttributeType"];

    private static bool Same( JsonNode a, JsonNode b ) => JsonNode.DeepEquals( a, b );
}
