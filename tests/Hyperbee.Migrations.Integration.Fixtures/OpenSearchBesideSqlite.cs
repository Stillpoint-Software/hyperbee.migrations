using Hyperbee.Migrations.Providers.OpenSearch.Resources;

namespace Hyperbee.Migrations.Integration.Fixtures;

[Migration( 9302, null, null, true, Profile )]
public class OpenSearchBesideSqlite( OpenSearchResourceRunner<OpenSearchBesideSqlite> runner ) : Migration
{
    public const string Profile = "opensearch-beside-sqlite";

    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );
}
