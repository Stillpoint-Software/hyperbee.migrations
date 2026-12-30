using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hyperbee.Migrations.Providers.DynamoDB.Resources;

// The namespace matches the Resources folder on purpose: ResourceHelper looks a script up
// as {migration namespace}.{version}-{name}.*, which is then exactly the logical name that
// MSBuild gives Resources\{version}-{name}\*.
namespace Hyperbee.Migrations.Integration.Tests.DynamoDB.Resources;

#if INTEGRATIONS

public static class DynamoDBFixture
{
    // Every fixture carries it, because other tests run each migration in this assembly
    // that has no profile.
    public const string Profile = "dynamodb-runner";
}

[Migration( 1000, null, null, true, DynamoDBFixture.Profile )]
public class CreateUsers( DynamoDBResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.StatementsFromAsync( "create.pql", cancellationToken );
}

[Migration( 2000, null, null, true, DynamoDBFixture.Profile )]
public class SeedUsers( DynamoDBResourceRunner<SeedUsers> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.DocumentsFromAsync( ["users"], cancellationToken );
        await runner.StatementsFromAsync( "seed.pql", cancellationToken );
    }

    public override Task DownAsync( CancellationToken cancellationToken = default ) =>
        runner.StatementsFromAsync( "down.pql", cancellationToken );
}

[Migration( 3000, null, null, true, DynamoDBFixture.Profile )]
public class BrokenScript( DynamoDBResourceRunner<BrokenScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.StatementsFromAsync( "broken.pql", cancellationToken );
}

[Migration( 4000, null, null, true, DynamoDBFixture.Profile )]
public class ReplacesIndex( DynamoDBResourceRunner<ReplacesIndex> runner ) : Migration
{
    // Twice, because a script that failed at its end runs again from the start.
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.StatementsFromAsync( ["index.pql", "index.pql"], cancellationToken );
}

[Migration( 5000, null, null, true, DynamoDBFixture.Profile, Replaces = new long[] { 1000, 2000 } )]
public class SquashedUsers : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        throw new InvalidOperationException( "must not run where 1000 and 2000 are applied" );
}

// Gives every item of a large table a new attribute that is made of two old ones.
[Migration( 8000, null, null, true, DynamoDBFixture.Profile )]
public class BackfillFullName( IAmazonDynamoDB client, BackfillProbe probe ) : Migration, IContinuousMigration
{
    public const int BatchSize = 100;

    private Dictionary<string, AttributeValue> _position;
    private bool _done;

    public Task<bool> StartAsync( CancellationToken cancellationToken = default ) => Task.FromResult( true );

    // One batch. An item that already has a value is passed over, whether an earlier run or
    // the application wrote it.
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var page = await client.ScanAsync( new ScanRequest { TableName = "person", Limit = BatchSize, ExclusiveStartKey = _position }, cancellationToken );
        var copied = await Task.WhenAll( page.Items.Where( item => !item.ContainsKey( "full_name" ) ).Select( CopyAsync ) );

        _position = page.LastEvaluatedKey;
        _done = _position is not { Count: > 0 };

        await probe.BatchDoneAsync( copied.Count( x => x ) );

        async Task<bool> CopyAsync( Dictionary<string, AttributeValue> item )
        {
            try
            {
                await client.UpdateItemAsync( new UpdateItemRequest
                {
                    TableName = "person",
                    Key = new() { ["id"] = item["id"] },
                    UpdateExpression = "SET full_name = :name",
                    ConditionExpression = "attribute_not_exists(full_name) AND first_name = :first AND last_name = :last",
                    ExpressionAttributeValues = new()
                    {
                        [":name"] = new( $"{item["first_name"].S} {item["last_name"].S}" ),
                        [":first"] = item["first_name"],
                        [":last"] = item["last_name"]
                    }
                }, cancellationToken );
                return true;
            }
            catch ( ConditionalCheckFailedException )
            {
                return false; // the application, which writes the new attribute too, was first
            }
        }
    }

    public Task<bool> StopAsync( CancellationToken cancellationToken = default ) => Task.FromResult( _done );
}

// Counts the batches, and lets a test act between two of them.
public class BackfillProbe
{
    public int Batches { get; private set; }
    public int Items { get; private set; }
    public Func<int, Task> AfterBatch { get; set; }

    public Task BatchDoneAsync( int items )
    {
        Items += items;
        return AfterBatch?.Invoke( ++Batches ) ?? Task.CompletedTask;
    }
}

#endif
