using Hyperbee.Migrations.Providers.Sqlite.Resources;

namespace Hyperbee.Migrations.Sqlite.Samples.Migrations;

[Migration( 1000 )]
public class CreateInitialSchema( SqliteResourceRunner<CreateInitialSchema> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // create the users and products tables
        await resourceRunner.AllSqlFromAsync( cancellationToken );
    }
}
