using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Sqlite;

/// <summary>
/// SQLite-typed <see cref="MigrationRunner"/> subclass (per ADR-0023).
/// Provides a unique DI handle (<c>GetRequiredService&lt;SqliteMigrationRunner&gt;()</c>)
/// so multi-provider hosts can resolve each provider's runner independently
/// without shadowing.
/// </summary>
/// <remarks>
/// All behavior lives in the base type. This subclass exists for type
/// identity only.
/// </remarks>
public sealed class SqliteMigrationRunner : MigrationRunner
{
    public SqliteMigrationRunner(
        IMigrationRecordStore recordStore,
        SqliteMigrationOptions options,
        ILoggerFactory loggerFactory )
        : base( recordStore, options, loggerFactory )
    {
    }
}
