namespace Hyperbee.Migrations.Providers.MySql;

/// <summary>Options for the MySQL and MariaDB provider.</summary>
/// <remarks>
/// The tables live in the database that the connection string names. MySQL has no schemas
/// inside a database, so there is no option for one.
/// </remarks>
public class MySqlMigrationOptions : MigrationOptions
{
    public const string DefaultMigrationTable = "migration_ledger";
    public const string DefaultLockTable = "migration_ledger_lock";
    public const string DefaultReplacesTable = "migration_ledger_replaces";

    /// <summary>The ledger table. One row per applied migration.</summary>
    public string TableName { get; set; }

    /// <summary>The lock table. Its only row records the holder, if there is one, and when the lock expires.</summary>
    public string LockName { get; set; }

    /// <summary>The child table with one row per (squash record, replaced version) pair.</summary>
    public string ReplacesName { get; set; }

    /// <summary>
    /// How long the lock outlives a runner that stopped without releasing it. The lock is
    /// renewed while migrations run, so it does not limit how long they may take.
    /// </summary>
    public TimeSpan LockMaxLifetime { get; set; }

    public MySqlMigrationOptions()
        : this( null )
    {
    }

    public MySqlMigrationOptions( IMigrationActivator migrationActivator )
        : base( migrationActivator )
    {
        TableName = DefaultMigrationTable;
        LockName = DefaultLockTable;
        ReplacesName = DefaultReplacesTable;

        LockMaxLifetime = TimeSpan.FromHours( 1 );
    }
}
