using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.MySql;

/// <summary>
/// MySQL-typed <see cref="MigrationRunner"/> subclass (per ADR-0023), so that
/// multi-provider hosts can resolve each provider's runner independently. All behavior
/// lives in the base type.
/// </summary>
public sealed class MySqlMigrationRunner : MigrationRunner
{
    public MySqlMigrationRunner(
        IMigrationRecordStore recordStore,
        MySqlMigrationOptions options,
        ILoggerFactory loggerFactory )
        : base( recordStore, options, loggerFactory )
    {
    }
}
