using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;

namespace Hyperbee.Migrations.Providers.DynamoDB;

internal static class DynamoDBTableExtensions
{
    public static async Task<TableDescription> FindTableAsync( this IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken )
    {
        try
        {
            return (await client.DescribeTableAsync( tableName, cancellationToken ).ConfigureAwait( false )).Table;
        }
        catch ( ResourceNotFoundException )
        {
            return null;
        }
    }

    // DynamoDB changes tables in the background, and accepts no further change until it is
    // done. Building an index on a large table can take hours.
    public static Task WaitForActiveAsync( this IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken ) =>
        WaitAsync( client, tableName, IsActive, cancellationToken );

    public static Task WaitForRemovalAsync( this IAmazonDynamoDB client, string tableName, CancellationToken cancellationToken ) =>
        WaitAsync( client, tableName, table => table == null, cancellationToken );

    private static bool IsActive( TableDescription table ) =>
        table != null
        && table.TableStatus == TableStatus.ACTIVE
        && (table.GlobalSecondaryIndexes ?? []).All( index => index.IndexStatus == IndexStatus.ACTIVE );

    private static async Task WaitAsync( IAmazonDynamoDB client, string tableName, Func<TableDescription, bool> done, CancellationToken cancellationToken )
    {
        var delay = TimeSpan.FromMilliseconds( 100 );

        while ( !done( await client.FindTableAsync( tableName, cancellationToken ).ConfigureAwait( false ) ) )
        {
            await Task.Delay( delay, cancellationToken ).ConfigureAwait( false );
            delay = TimeSpan.FromSeconds( Math.Min( 10, delay.TotalSeconds * 1.5 ) );
        }
    }
}
