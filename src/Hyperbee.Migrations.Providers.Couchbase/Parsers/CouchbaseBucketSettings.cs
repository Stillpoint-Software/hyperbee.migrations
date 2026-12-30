using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using Couchbase.KeyValue;
using Couchbase.Management.Buckets;

namespace Hyperbee.Migrations.Providers.Couchbase.Parsers;

// CREATE BUCKET, read and written. The settings that have no keyword of their own are in
// WITH { ... }, under the names that Couchbase's REST API uses.
internal static class CouchbaseBucketSettings
{
    private static readonly (string Name, EvictionPolicyType Value)[] Eviction =
    [
        ("valueOnly", EvictionPolicyType.ValueOnly),
        ("fullEviction", EvictionPolicyType.FullEviction),
        ("noEviction", EvictionPolicyType.NoEviction),
        ("nruEviction", EvictionPolicyType.NotRecentlyUsed)
    ];

    private static readonly (string Name, DurabilityLevel Value)[] Durability =
    [
        ("none", DurabilityLevel.None),
        ("majority", DurabilityLevel.Majority),
        ("majorityAndPersistActive", DurabilityLevel.MajorityAndPersistToActive),
        ("persistToMajority", DurabilityLevel.PersistToMajority)
    ];

    private static readonly (string Name, ConflictResolutionType Value)[] ConflictResolution =
    [
        ("seqno", ConflictResolutionType.SequenceNumber),
        ("lww", ConflictResolutionType.Timestamp),
        ("custom", ConflictResolutionType.Custom)
    ];

    private static readonly (string Name, CompressionMode Value)[] Compression =
    [
        ("off", CompressionMode.Off),
        ("passive", CompressionMode.Passive),
        ("active", CompressionMode.Active)
    ];

    private static readonly (string Name, StorageBackend Value)[] Storage =
    [
        ("couchstore", StorageBackend.Couchstore),
        ("magma", StorageBackend.Magma)
    ];

    public static void Apply( string json, BucketSettings settings )
    {
        foreach ( var (name, value) in JsonNode.Parse( json )!.AsObject() )
        {
            switch ( name )
            {
                case "evictionPolicy": settings.EvictionPolicy = Value( Eviction, name, value ); break;
                case "durabilityMinLevel": settings.DurabilityMinimumLevel = Value( Durability, name, value ); break;
                case "conflictResolutionType": settings.ConflictResolutionType = Value( ConflictResolution, name, value ); break;
                case "compressionMode": settings.CompressionMode = Value( Compression, name, value ); break;
                case "storageBackend": settings.StorageBackend = Value( Storage, name, value ); break;
                case "maxTTL": settings.MaxTtl = value!.GetValue<int>(); break;
                case "replicaIndex": settings.ReplicaIndexes = value!.GetValue<bool>(); break;
                default: throw new NotSupportedException( $"Unknown bucket setting `{name}`." );
            }
        }
    }

    // What a plain CREATE BUCKET gives is left out.
    public static string ToStatement( BucketSettings settings )
    {
        var ephemeral = settings.BucketType == BucketType.Ephemeral;
        var options = new JsonObject();

        if ( settings.EvictionPolicy is { } eviction && eviction != (ephemeral ? EvictionPolicyType.NoEviction : EvictionPolicyType.ValueOnly) )
            options["evictionPolicy"] = Name( Eviction, eviction );
        if ( settings.DurabilityMinimumLevel != DurabilityLevel.None )
            options["durabilityMinLevel"] = Name( Durability, settings.DurabilityMinimumLevel );
        if ( settings.ConflictResolutionType is { } conflict && conflict != ConflictResolutionType.SequenceNumber )
            options["conflictResolutionType"] = Name( ConflictResolution, conflict );
        if ( settings.CompressionMode is { } compression && compression != CompressionMode.Passive )
            options["compressionMode"] = Name( Compression, compression );
        if ( settings.StorageBackend == StorageBackend.Magma )
            options["storageBackend"] = Name( Storage, StorageBackend.Magma );
        if ( settings.MaxTtl != 0 )
            options["maxTTL"] = settings.MaxTtl;
        if ( settings.ReplicaIndexes )
            options["replicaIndex"] = true;

        return $"CREATE BUCKET `{settings.Name}` TYPE {settings.BucketType.ToString().ToUpperInvariant()} RAMQUOTA {settings.RamQuotaMB}"
            + (settings.FlushEnabled ? " FLUSH ENABLED" : "")
            + (settings.NumReplicas > 0 ? $" REPLICAS {settings.NumReplicas}" : "")
            + (options.Count > 0 ? $" WITH {options.ToJsonString()}" : "");
    }

    private static T Value<T>( IEnumerable<(string Name, T Value)> names, string setting, JsonNode value )
    {
        var text = value!.GetValue<string>();
        foreach ( var (name, result) in names )
        {
            if ( name.Equals( text, StringComparison.OrdinalIgnoreCase ) )
                return result;
        }

        throw new NotSupportedException( $"Unknown value `{text}` for bucket setting `{setting}`." );
    }

    private static string Name<T>( IEnumerable<(string Name, T Value)> names, T value ) =>
        names.First( pair => EqualityComparer<T>.Default.Equals( pair.Value, value ) ).Name;
}
