using Hyperbee.Migrations.Providers.Cassandra.Resources;

namespace Hyperbee.Migrations.Cassandra.Samples.Migrations;

// [StructuralOnly] lets the next run start this migration again after a failure. That is safe
// here because every statement says IF NOT EXISTS.
[Migration( 1000 )]
[StructuralOnly]
public class CreateInitialSchema( CassandraResourceRunner<CreateInitialSchema> resourceRunner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // create the keyspace, the users table and the products table
        await resourceRunner.CqlFromAsync( "CreateTables.cql", cancellationToken );
    }
}
