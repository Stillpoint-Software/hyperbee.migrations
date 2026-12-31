using Hyperbee.Migrations.Providers.SqlServer.Resources;

namespace Hyperbee.Migrations.SqlServer.Samples.Migrations;

[Migration( 2000 )]
public class AddSecondaryIndexes( SqlServerResourceRunner<AddSecondaryIndexes> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // create secondary indexes on users and products tables
        await resourceRunner.AllSqlFromAsync( cancellationToken );
    }
}
