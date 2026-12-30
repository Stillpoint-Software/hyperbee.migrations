using Aerospike.Client;
using Hyperbee.Migrations.Providers.Aerospike.Extensions;
using Hyperbee.Migrations.Providers.Aerospike.Parsers;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Aerospike.Resources;

/// <summary>
/// Runs parsed statements. <see cref="AerospikeResourceRunner{TMigration}"/> and the check of a
/// generated squash both use it, so a script that passes the check also runs as a migration.
/// </summary>
internal static class AerospikeStatementExecutor
{
    public static async Task RunScriptAsync( IAerospikeClient client, string script, CancellationToken cancellationToken )
    {
        foreach ( var item in new AerospikeStatementParser().ParseScript( script ) )
            await ExecuteAsync( client, item, logger: null, cancellationToken ).ConfigureAwait( false );
    }

    public static async Task ExecuteAsync( IAerospikeClient client, AerospikeStatementItem item, ILogger logger, CancellationToken cancellationToken )
    {
        cancellationToken.ThrowIfCancellationRequested();

        switch ( item.StatementType )
        {
            case AerospikeStatementType.CreateIndex:
                await CreateIndexAsync( client, item, logger, cancellationToken ).ConfigureAwait( false );
                break;

            case AerospikeStatementType.DropIndex:
                logger?.LogInformation( "DROP INDEX {namespace} {indexName}", item.Namespace, item.IndexName );
                await client.DropIndexAsync( item.Namespace, item.SetName, item.IndexName ).ConfigureAwait( false );
                break;

            case AerospikeStatementType.CreateSet:
                logger?.LogInformation( "CREATE SET {namespace}.{set} (Aerospike creates sets implicitly on first write)", item.Namespace, item.SetName );
                break;

            case AerospikeStatementType.Insert:
                logger?.LogInformation( "INSERT INTO {namespace}.{set} (use DocumentsFromAsync for document insertion)", item.Namespace, item.SetName );
                break;

            case AerospikeStatementType.Delete:
                logger?.LogInformation( "DELETE FROM {namespace}.{set} (use direct client operations for record deletion)", item.Namespace, item.SetName );
                break;

            default:
                throw new ArgumentOutOfRangeException( nameof( item ) );
        }
    }

    private static Task CreateIndexAsync( IAerospikeClient client, AerospikeStatementItem item, ILogger logger, CancellationToken cancellationToken )
    {
        var indexType = item.IndexType switch
        {
            AerospikeIndexType.Numeric => IndexType.NUMERIC,
            AerospikeIndexType.Geo2DSphere => IndexType.GEO2DSPHERE,
            _ => IndexType.STRING
        };

        var mode = item.Recreate ? IndexCreateMode.Recreate : IndexCreateMode.Missing;

        if ( mode == IndexCreateMode.Recreate )
            logger?.LogInformation( "@RECREATE index '{indexName}'", item.IndexName );

        logger?.LogInformation( "CREATE INDEX {indexName} ON {namespace}.{set} ({bin}) {type}",
            item.IndexName, item.Namespace, item.SetName, item.BinName, indexType );

        return client.CreateIndexAsync(
            item.Namespace, item.SetName, item.IndexName, item.BinName, indexType,
            mode, item.WaitReady, timeout: null, cancellationToken );
    }
}
