namespace Hyperbee.Migrations.Providers.SqlServer;

/// <summary>Options for the SQL Server provider.</summary>
public class SqlServerMigrationOptions : MigrationOptions
{
    public const string DefaultSchema = "migration";
    public const string DefaultMigrationTable = "ledger";
    public const string DefaultLockTable = "ledger_lock";
    public const string DefaultReplacesTable = "ledger_replaces";

    /// <summary>The schema that holds the provider's tables. Created on first run if it does not exist.</summary>
    public string SchemaName { get; set; }

    /// <summary>The ledger table. One row per applied migration.</summary>
    public string TableName { get; set; }

    /// <summary>The lock table. At most one row, which records its holder and when it expires.</summary>
    public string LockName { get; set; }

    /// <summary>
    /// The child table with one row per (squash record, replaced version) pair. SQL Server
    /// has no array type, so <c>Replaces</c> is not a column of the ledger.
    /// </summary>
    public string ReplacesName { get; set; }

    /// <summary>
    /// How long a lock stays valid before another runner may take it over. Set it longer
    /// than your longest migration run.
    /// </summary>
    public TimeSpan LockMaxLifetime { get; set; }

    public SqlServerMigrationOptions()
        : this( null )
    {
    }

    public SqlServerMigrationOptions( IMigrationActivator migrationActivator )
        : base( migrationActivator )
    {
        SchemaName = DefaultSchema;
        TableName = DefaultMigrationTable;
        LockName = DefaultLockTable;
        ReplacesName = DefaultReplacesTable;

        LockMaxLifetime = TimeSpan.FromHours( 1 );
    }
}
