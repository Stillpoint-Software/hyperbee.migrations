using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.SqlServer;

/// <summary>
/// SQL Server-typed <see cref="MigrationRunner"/> subclass (per ADR-0023), so that
/// multi-provider hosts can resolve each provider's runner independently. All behavior
/// lives in the base type.
/// </summary>
public sealed class SqlServerMigrationRunner : MigrationRunner
{
    public SqlServerMigrationRunner(
        IMigrationRecordStore recordStore,
        SqlServerMigrationOptions options,
        ILoggerFactory loggerFactory )
        : base( recordStore, options, loggerFactory )
    {
    }
}
