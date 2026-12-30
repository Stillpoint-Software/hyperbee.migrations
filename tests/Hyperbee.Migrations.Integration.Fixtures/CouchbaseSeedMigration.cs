using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "Hyperbee.Migrations.Integration.Fixtures" )]

namespace Hyperbee.Migrations.Integration.Fixtures;

// Names the embedded documents.
[Migration( 9301, null, null, true, "couchbase-seed-fixture" )]
public class CouchbaseSeedMigration : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}
