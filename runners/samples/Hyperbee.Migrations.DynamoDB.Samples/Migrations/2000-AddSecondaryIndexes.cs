using Hyperbee.Migrations.Providers.DynamoDB.Resources;

namespace Hyperbee.Migrations.DynamoDB.Samples.Migrations;

[Migration( 2000 )]
[StructuralOnly]
public class AddSecondaryIndexes( DynamoDBResourceRunner<AddSecondaryIndexes> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // find users by email, and let old ones expire
        await resourceRunner.StatementsFromAsync( "CreateIndexes.pql", cancellationToken );
    }
}
