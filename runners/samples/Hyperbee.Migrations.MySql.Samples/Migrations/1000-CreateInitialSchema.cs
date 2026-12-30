using Hyperbee.Migrations.Providers.MySql.Resources;

namespace Hyperbee.Migrations.MySql.Samples.Migrations;

// [StructuralOnly] lets the next run start this migration again after a failure. That is safe
// here because every statement in the script can run twice.
[Migration( 1000 )]
[StructuralOnly]
public class CreateInitialSchema( MySqlResourceRunner<CreateInitialSchema> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // create the users table and the products table
        await resourceRunner.AllSqlFromAsync( cancellationToken );
    }
}
