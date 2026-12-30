using Hyperbee.Migrations.Providers.Cassandra.Resources;

namespace Hyperbee.Migrations.Cassandra.Samples.Migrations;

[Migration( 2000 )]
[StructuralOnly]
public class AddSecondaryIndexes( CassandraResourceRunner<AddSecondaryIndexes> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // find users by email, and products by name
        await resourceRunner.CqlFromAsync( "CreateIndexes.cql", cancellationToken );
    }
}
