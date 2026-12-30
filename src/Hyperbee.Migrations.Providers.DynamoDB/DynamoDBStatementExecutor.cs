using System.Text.Json;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hyperbee.Migrations.Providers.DynamoDB.Parsers;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.DynamoDB;

// Runs one statement and waits until DynamoDB has finished it. A statement whose work is
// already done is passed over, so that a script that failed halfway can run again (ADR-0027).
internal sealed class DynamoDBStatementExecutor( IAmazonDynamoDB client, ILogger logger )
{
    public async Task ExecuteAsync( DynamoDBStatement statement, CancellationToken cancellationToken )
    {
        logger?.LogInformation( "{type} {table}", statement.Type, statement.TableName );

        switch ( statement.Type )
        {
            case DynamoDBStatementType.CreateTable:
                await CreateTableAsync( statement, cancellationToken ).ConfigureAwait( false );
                break;

            case DynamoDBStatementType.UpdateTable:
                await UpdateTableAsync( statement, cancellationToken ).ConfigureAwait( false );
                break;

            case DynamoDBStatementType.DropTable:
                await DropTableAsync( statement.TableName, cancellationToken ).ConfigureAwait( false );
                break;

            case DynamoDBStatementType.UpdateTimeToLive:
                await UpdateTimeToLiveAsync( statement, cancellationToken ).ConfigureAwait( false );
                break;

            case DynamoDBStatementType.PartiQL:
                await client.ExecuteStatementAsync( new ExecuteStatementRequest { Statement = statement.Body }, cancellationToken ).ConfigureAwait( false );
                break;

            default:
                throw new ArgumentOutOfRangeException( nameof( statement ) );
        }
    }

    private async Task CreateTableAsync( DynamoDBStatement statement, CancellationToken cancellationToken )
    {
        var request = Read<CreateTableRequest>( statement );
        request.TableName = SameTable( statement, request.TableName );

        try
        {
            await client.CreateTableAsync( request, cancellationToken ).ConfigureAwait( false );
        }
        catch ( ResourceInUseException )
        {
            logger?.LogInformation( "{type} {table} skipped (already exists)", statement.Type, statement.TableName );
        }

        await client.WaitForActiveAsync( statement.TableName, cancellationToken ).ConfigureAwait( false );
    }

    private async Task UpdateTableAsync( DynamoDBStatement statement, CancellationToken cancellationToken )
    {
        var request = Read<UpdateTableRequest>( statement );
        request.TableName = SameTable( statement, request.TableName );

        if ( request.GlobalSecondaryIndexUpdates is { Count: > 0 } updates )
        {
            var table = await client.FindTableAsync( statement.TableName, cancellationToken ).ConfigureAwait( false );
            var indexes = new HashSet<string>( (table?.GlobalSecondaryIndexes ?? []).Select( index => index.IndexName ) );
            var remaining = updates
                .Where( update => update.Create == null || !indexes.Contains( update.Create.IndexName ) )
                .Where( update => update.Delete == null || indexes.Contains( update.Delete.IndexName ) )
                .ToList();

            if ( remaining.Count < updates.Count )
            {
                logger?.LogInformation( "{type} {table}: {count} index change(s) skipped (already made)", statement.Type, statement.TableName, updates.Count - remaining.Count );

                if ( remaining.Count == 0 )
                {
                    // Attribute definitions only describe the keys of the indexes.
                    request.GlobalSecondaryIndexUpdates = null;
                    request.AttributeDefinitions = null;

                    if ( IsEmpty( request ) )
                    {
                        await client.WaitForActiveAsync( statement.TableName, cancellationToken ).ConfigureAwait( false );
                        return;
                    }
                }
                else
                {
                    request.GlobalSecondaryIndexUpdates = remaining;
                }
            }
        }

        await client.UpdateTableAsync( request, cancellationToken ).ConfigureAwait( false );
        await client.WaitForActiveAsync( statement.TableName, cancellationToken ).ConfigureAwait( false );
    }

    private static bool IsEmpty( UpdateTableRequest request ) =>
        JsonSerializer.SerializeToElement( request, DynamoDBJson.Options ).EnumerateObject().All( property => property.Name == nameof( request.TableName ) );

    private async Task DropTableAsync( string tableName, CancellationToken cancellationToken )
    {
        try
        {
            await client.DeleteTableAsync( tableName, cancellationToken ).ConfigureAwait( false );
        }
        catch ( ResourceNotFoundException )
        {
            logger?.LogInformation( "DropTable {table} skipped (does not exist)", tableName );
        }

        await client.WaitForRemovalAsync( tableName, cancellationToken ).ConfigureAwait( false );
    }

    private async Task UpdateTimeToLiveAsync( DynamoDBStatement statement, CancellationToken cancellationToken )
    {
        var wanted = Read<TimeToLiveSpecification>( statement );
        var current = (await client.DescribeTimeToLiveAsync( statement.TableName, cancellationToken ).ConfigureAwait( false )).TimeToLiveDescription;
        var enabled = current?.TimeToLiveStatus == TimeToLiveStatus.ENABLED || current?.TimeToLiveStatus == TimeToLiveStatus.ENABLING;

        if ( enabled == (wanted.Enabled ?? false) && (!enabled || current.AttributeName == wanted.AttributeName) )
        {
            logger?.LogInformation( "{type} {table} skipped (already set)", statement.Type, statement.TableName );
            return;
        }

        await client.UpdateTimeToLiveAsync(
            new UpdateTimeToLiveRequest { TableName = statement.TableName, TimeToLiveSpecification = wanted }, cancellationToken ).ConfigureAwait( false );
    }

    private static T Read<T>( DynamoDBStatement statement )
    {
        try
        {
            return JsonSerializer.Deserialize<T>( statement.Body, DynamoDBJson.Options );
        }
        catch ( JsonException ex )
        {
            throw new MigrationException( $"The parameters of {statement.Type} `{statement.TableName}` are not valid: {ex.Message}", ex );
        }
    }

    // A pasted AWS CLI skeleton has the name in the JSON as well.
    private static string SameTable( DynamoDBStatement statement, string inBody ) =>
        inBody == null || inBody == statement.TableName
            ? statement.TableName
            : throw new MigrationException( $"The statement names the table `{statement.TableName}`, but its parameters name `{inBody}`." );
}
