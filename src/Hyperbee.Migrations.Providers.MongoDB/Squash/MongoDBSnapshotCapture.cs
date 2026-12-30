using MongoDB.Bson;
using MongoDB.Bson.IO;
using MongoDB.Driver;

namespace Hyperbee.Migrations.Providers.MongoDB.Squash;

/// <summary>
/// Reads the structure of a MongoDB server as the statements that build it.
/// </summary>
/// <remarks>
/// <para>
/// Each collection, view and index is one <c>RUN COMMAND</c> statement, which the migration
/// runner can execute. Two servers have the same structure when the statements are the same.
/// </para>
/// <para>
/// The commands are in canonical Extended JSON, which keeps every BSON type. The order of keys
/// is kept too: it is part of a compound index.
/// </para>
/// </remarks>
public static class MongoDBSnapshotCapture
{
    private static readonly string[] ServerDatabases = ["admin", "config", "local"];

    private static readonly JsonWriterSettings Json = new() { OutputMode = JsonOutputMode.CanonicalExtendedJson };

    /// <summary>
    /// Reads every database except the server's own. A migration can write to any of them.
    /// </summary>
    public static async Task<IReadOnlyList<string>> CaptureAsync( IMongoClient client, CancellationToken cancellationToken = default )
    {
        if ( client == null )
            throw new ArgumentNullException( nameof( client ) );

        using var cursor = await client.ListDatabaseNamesAsync( cancellationToken ).ConfigureAwait( false );
        var names = await cursor.ToListAsync( cancellationToken ).ConfigureAwait( false );

        var statements = new List<string>();
        foreach ( var name in names.Except( ServerDatabases ).OrderBy( name => name, StringComparer.Ordinal ) )
            statements.AddRange( await CaptureAsync( client.GetDatabase( name ), cancellationToken ).ConfigureAwait( false ) );

        return statements;
    }

    private static async Task<IReadOnlyList<string>> CaptureAsync( IMongoDatabase database, CancellationToken cancellationToken )
    {
        using var cursor = await database.ListCollectionsAsync( cancellationToken: cancellationToken ).ConfigureAwait( false );
        var collections = await cursor.ToListAsync( cancellationToken ).ConfigureAwait( false );

        var creates = new List<string>();
        var indexes = new List<string>();

        foreach ( var collection in collections.OrderBy( doc => doc["name"].AsString, StringComparer.Ordinal ) )
        {
            var name = collection["name"].AsString;

            // the server makes these itself, for views and time series
            if ( name.StartsWith( "system.", StringComparison.Ordinal ) )
                continue;

            creates.Add( CreateCollection( database.DatabaseNamespace.DatabaseName, collection ) );

            // a view has no indexes, and the server refuses to list them
            if ( collection.GetValue( "type", "collection" ) == "view" )
                continue;

            using var indexCursor = await database.GetCollection<BsonDocument>( name ).Indexes
                .ListAsync( cancellationToken ).ConfigureAwait( false );

            foreach ( var index in (await indexCursor.ToListAsync( cancellationToken ).ConfigureAwait( false ))
                .OrderBy( doc => doc["name"].AsString, StringComparer.Ordinal ) )
            {
                // every collection gets this one with its creation
                if ( index["name"] != "_id_" )
                    indexes.Add( CreateIndex( database.DatabaseNamespace.DatabaseName, name, index ) );
            }
        }

        return [.. creates, .. indexes];
    }

    /// <param name="database">The database name.</param>
    /// <param name="collection">An entry of <c>listCollections</c>.</param>
    internal static string CreateCollection( string database, BsonDocument collection )
    {
        var command = new BsonDocument( "create", collection["name"] );
        command.AddRange( collection.GetValue( "options", new BsonDocument() ).AsBsonDocument );
        return RunCommand( database, command );
    }

    /// <param name="database">The database name.</param>
    /// <param name="collection">The collection name.</param>
    /// <param name="index">An entry of <c>listIndexes</c>.</param>
    internal static string CreateIndex( string database, string collection, BsonDocument index )
    {
        // the server chooses the index format, and old servers add the namespace
        var definition = new BsonDocument( index.Where( element => element.Name is not ("v" or "ns") ) );
        return RunCommand( database, new BsonDocument
        {
            { "createIndexes", collection },
            { "indexes", new BsonArray { definition } }
        } );
    }

    private static string RunCommand( string database, BsonDocument command ) =>
        $"RUN COMMAND ON `{database}` {command.ToJson( Json )}";
}
