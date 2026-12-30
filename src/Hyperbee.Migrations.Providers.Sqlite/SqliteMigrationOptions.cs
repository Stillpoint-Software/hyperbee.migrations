namespace Hyperbee.Migrations.Providers.Sqlite;

/// <summary>
/// Options for the SQLite provider.
/// </summary>
/// <remarks>
/// <para>
/// There is deliberately no <c>SchemaName</c>. SQLite has no schemas: a connection
/// sees <c>main</c>, <c>temp</c>, and whatever the consumer has <c>ATTACH</c>ed.
/// The Postgres provider's <c>SchemaName</c> namespaces its two tables inside one
/// database; here the database file named by the connection string *is* that
/// namespace, so carrying the option forward would give it nothing to do. An
/// attached-database alias was considered and rejected: the provider opens its own
/// connections, so an alias it did not attach itself would not resolve, and
/// attaching on its behalf would put a second database file under the provider's
/// control without the consumer naming it. Use a distinct <see cref="TableName"/>
/// and <see cref="LockName"/> if the ledger must share a file with application
/// tables.
/// </para>
/// </remarks>
public class SqliteMigrationOptions : MigrationOptions
{
    public const string DefaultMigrationTable = "migration_ledger";
    public const string DefaultLockTable = "migration_ledger_lock";
    public const string DefaultReplacesTable = "migration_ledger_replaces";

    /// <summary>The ledger table. One row per applied migration.</summary>
    public string TableName { get; set; }

    /// <summary>
    /// The lock table. At most one row, id 1, carrying the holder's owner token
    /// alongside its acquisition and expiry timestamps.
    /// </summary>
    public string LockName { get; set; }

    /// <summary>
    /// The child table holding one row per (squash record, replaced version) pair.
    /// SQLite has no array type, so <c>Replaces</c> is normalized out of the ledger
    /// row rather than encoded into it.
    /// </summary>
    public string ReplacesName { get; set; }

    /// <summary>
    /// How long the lock outlives a runner that stopped without releasing it. The lock is
    /// renewed while migrations run, so it does not limit how long they may take.
    /// Takeover is a single statement guarded on the stored expiry, so exactly one
    /// of several runners that all find the row expired acquires it.
    /// </summary>
    public TimeSpan LockMaxLifetime { get; set; }

    public SqliteMigrationOptions()
        : this( null )
    {
    }

    public SqliteMigrationOptions( IMigrationActivator migrationActivator )
        : base( migrationActivator )
    {
        TableName = DefaultMigrationTable;
        LockName = DefaultLockTable;
        ReplacesName = DefaultReplacesTable;

        LockMaxLifetime = TimeSpan.FromHours( 1 );
    }

    public void Deconstruct( out string tableName, out string lockName, out string replacesName )
    {
        tableName = TableName;
        lockName = LockName;
        replacesName = ReplacesName;
    }
}
