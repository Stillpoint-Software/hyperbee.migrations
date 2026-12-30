using Hyperbee.Migrations.Providers.MySql.Resources;

namespace Hyperbee.Migrations.MySql.Samples.Migrations;

[Migration( 2000 )]
public class AddSecondaryIndexes( MySqlResourceRunner<AddSecondaryIndexes> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // create secondary indexes on users and products tables
        await resourceRunner.AllSqlFromAsync( cancellationToken );
    }
}
