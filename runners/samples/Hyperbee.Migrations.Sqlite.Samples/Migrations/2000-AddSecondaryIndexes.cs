using Hyperbee.Migrations.Providers.Sqlite.Resources;

namespace Hyperbee.Migrations.Sqlite.Samples.Migrations;

[Migration( 2000 )]
public class AddSecondaryIndexes( SqliteResourceRunner<AddSecondaryIndexes> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // index the users and products tables, and add a view and a trigger
        await resourceRunner.AllSqlFromAsync( cancellationToken );
    }
}
