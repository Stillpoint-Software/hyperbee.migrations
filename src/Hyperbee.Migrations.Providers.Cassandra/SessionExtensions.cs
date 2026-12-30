using Cassandra;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Cassandra;

internal static class SessionExtensions
{
    /// <summary>
    /// Executes a statement. If it changed the schema, waits until every node that is up has
    /// the change. A second change before that can leave the nodes with different schemas.
    /// </summary>
    public static async Task ExecuteAndAgreeAsync( this ISession session, IStatement statement, ILogger logger, CancellationToken cancellationToken )
    {
        cancellationToken.ThrowIfCancellationRequested();

        var result = await session.ExecuteAsync( statement ).ConfigureAwait( false );

        // The driver has waited for a few seconds already.
        if ( result.Info.IsSchemaInAgreement )
            return;

        logger?.LogWarning( "The nodes do not agree on the schema yet. Waiting." );

        while ( !await session.Cluster.Metadata.CheckSchemaAgreementAsync().ConfigureAwait( false ) )
            await Task.Delay( TimeSpan.FromSeconds( 1 ), cancellationToken ).ConfigureAwait( false );
    }
}
