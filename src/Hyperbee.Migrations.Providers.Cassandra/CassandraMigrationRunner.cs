using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Cassandra;

/// <summary>
/// Cassandra-typed <see cref="MigrationRunner"/> subclass (per ADR-0023), so that
/// multi-provider hosts can resolve each provider's runner independently. All behavior
/// lives in the base type.
/// </summary>
public sealed class CassandraMigrationRunner : MigrationRunner
{
    public CassandraMigrationRunner(
        IMigrationRecordStore recordStore,
        CassandraMigrationOptions options,
        ILoggerFactory loggerFactory )
        : base( recordStore, options, loggerFactory )
    {
    }
}
