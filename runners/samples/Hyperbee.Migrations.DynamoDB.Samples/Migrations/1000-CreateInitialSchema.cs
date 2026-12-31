using Hyperbee.Migrations.Providers.DynamoDB.Resources;

namespace Hyperbee.Migrations.DynamoDB.Samples.Migrations;

// [StructuralOnly] lets the next run start this migration again after a failure. That is safe
// here because the runner passes over a table that already exists.
[Migration( 1000 )]
[StructuralOnly]
public class CreateInitialSchema( DynamoDBResourceRunner<CreateInitialSchema> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // create the users table and the products table
        await resourceRunner.StatementsFromAsync( "CreateTables.pql", cancellationToken );
    }
}
