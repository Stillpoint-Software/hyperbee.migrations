using Hyperbee.Migrations.Providers.MongoDB.Parsers;
using Microsoft.Extensions.Logging;
using MongoDB.Bson;
using MongoDB.Driver;

namespace Hyperbee.Migrations.Providers.MongoDB.Resources;

// Runs parsed statements. The squash command uses it too, so that it checks a generated file with
// the code that will run it.
internal sealed class MongoDBStatementExecutor
{
    private readonly IMongoClient _client;
    private readonly ILogger _logger;

    public MongoDBStatementExecutor( IMongoClient client, ILogger logger )
    {
        _client = client;
        _logger = logger;
    }

    public static async Task RunScriptAsync( IMongoClient client, string script, CancellationToken cancellationToken )
    {
        var executor = new MongoDBStatementExecutor( client, logger: null );
        foreach ( var statement in new MongoStatementParser().ParseScript( script ) )
            await executor.ExecuteAsync( statement, cancellationToken ).ConfigureAwait( false );
    }

    public async Task ExecuteAsync( MongoStatementItem statementItem, CancellationToken cancellationToken )
    {
        switch ( statementItem.StatementType )
        {
            case MongoStatementType.CreateCollection:
                await CreateCollectionAsync( statementItem ).ConfigureAwait( false );
                break;

            case MongoStatementType.DropCollection:
                await DropCollectionAsync( statementItem ).ConfigureAwait( false );
                break;

            case MongoStatementType.CreateIndex:
                await CreateIndexAsync( statementItem, unique: false ).ConfigureAwait( false );
                break;

            case MongoStatementType.CreateUniqueIndex:
                await CreateIndexAsync( statementItem, unique: true ).ConfigureAwait( false );
                break;

            case MongoStatementType.DropIndex:
                await DropIndexAsync( statementItem ).ConfigureAwait( false );
                break;

            case MongoStatementType.Insert:
                _logger?.LogInformation( "INSERT INTO {database}.{collection} (use DocumentsFromAsync for document insertion)", statementItem.DatabaseName, statementItem.CollectionName );
                break;

            case MongoStatementType.RunCommand:
                await RunCommandAsync( statementItem, cancellationToken ).ConfigureAwait( false );
                break;

            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private async Task CreateCollectionAsync( MongoStatementItem item )
    {
        _logger?.LogInformation( "CREATE COLLECTION {database}.{collection}", item.DatabaseName, item.CollectionName );

        var db = _client.GetDatabase( item.DatabaseName );

        // Idempotent create (ADR-0027): MongoDB throws (NamespaceExists / code 48)
        // if the collection already exists. A migration interrupted after the
        // collection was created but before its journal row commits would, on
        // restart-and-replay, hit that error. Guard on existence so replay is a
        // no-op -- matching the existence-guarded create style of the Couchbase
        // and Aerospike runners.
        var filter = new BsonDocument( "name", item.CollectionName );
        using var existing = await db.ListCollectionNamesAsync(
            new ListCollectionNamesOptions { Filter = filter } ).ConfigureAwait( false );

        if ( await existing.AnyAsync().ConfigureAwait( false ) )
        {
            _logger?.LogInformation(
                "CREATE COLLECTION {database}.{collection} skipped (already exists)",
                item.DatabaseName, item.CollectionName );
            return;
        }

        await db.CreateCollectionAsync( item.CollectionName ).ConfigureAwait( false );
    }

    private async Task DropCollectionAsync( MongoStatementItem item )
    {
        _logger?.LogInformation( "DROP COLLECTION {database}.{collection}", item.DatabaseName, item.CollectionName );

        var db = _client.GetDatabase( item.DatabaseName );
        await db.DropCollectionAsync( item.CollectionName ).ConfigureAwait( false );
    }

    private async Task CreateIndexAsync( MongoStatementItem item, bool unique )
    {
        var kind = unique ? "UNIQUE INDEX" : "INDEX";
        _logger?.LogInformation( "CREATE {kind} {indexName} ON {database}.{collection}", kind, item.IndexName, item.DatabaseName, item.CollectionName );

        var db = _client.GetDatabase( item.DatabaseName );
        var collection = db.GetCollection<BsonDocument>( item.CollectionName );

        var keysBuilder = Builders<BsonDocument>.IndexKeys;
        IndexKeysDefinition<BsonDocument> keys = null;

        foreach ( var field in item.FieldNames )
        {
            keys = keys == null
                ? keysBuilder.Ascending( field )
                : keys.Ascending( field );
        }

        var options = new CreateIndexOptions
        {
            Name = item.IndexName,
            Unique = unique
        };

        var model = new CreateIndexModel<BsonDocument>( keys, options );
        await collection.Indexes.CreateOneAsync( model ).ConfigureAwait( false );
    }

    private async Task DropIndexAsync( MongoStatementItem item )
    {
        _logger?.LogInformation( "DROP INDEX {indexName} ON {database}.{collection}", item.IndexName, item.DatabaseName, item.CollectionName );

        var db = _client.GetDatabase( item.DatabaseName );
        var collection = db.GetCollection<BsonDocument>( item.CollectionName );
        await collection.Indexes.DropOneAsync( item.IndexName ).ConfigureAwait( false );
    }

    private async Task RunCommandAsync( MongoStatementItem item, CancellationToken cancellationToken )
    {
        var command = BsonDocument.Parse( item.Expression );
        var operation = command.ElementCount == 0 ? null : command.GetElement( 0 ).Name;
        _logger?.LogInformation( "RUN COMMAND {operation} ON {database}", operation, item.DatabaseName );

        try
        {
            await _client.GetDatabase( item.DatabaseName )
                .RunCommandAsync<BsonDocument>( command, cancellationToken: cancellationToken )
                .ConfigureAwait( false );
        }
        catch ( MongoCommandException ex ) when ( operation == "create" && ex.Code == NamespaceExists )
        {
            // The same rule as CREATE COLLECTION: a migration that was interrupted runs again.
            _logger?.LogWarning(
                "RUN COMMAND create {collection} ON {database} skipped (already exists)",
                command[0], item.DatabaseName );
        }
    }

    private const int NamespaceExists = 48;
}
