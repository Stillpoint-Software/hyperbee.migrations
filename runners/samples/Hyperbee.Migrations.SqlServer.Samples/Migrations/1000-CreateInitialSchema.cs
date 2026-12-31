using Hyperbee.Migrations.Providers.SqlServer.Resources;

namespace Hyperbee.Migrations.SqlServer.Samples.Migrations;

[Migration( 1000 )]
public class CreateInitialSchema( SqlServerResourceRunner<CreateInitialSchema> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // create the sample schema, users table, and products table
        await resourceRunner.AllSqlFromAsync( cancellationToken );
    }
}
