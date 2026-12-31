namespace Hyperbee.Migrations.Providers.DynamoDB;

/// <summary>Options for the DynamoDB provider.</summary>
public class DynamoDBMigrationOptions : MigrationOptions
{
    public const string DefaultMigrationTable = "migration_ledger";
    public const string DefaultLockName = "ledger_lock";

    /// <summary>
    /// The ledger table. One item per applied migration, and one for the lock. Table names are
    /// shared by everything in an AWS account and region, so give each application its own.
    /// </summary>
    public string TableName { get; set; }

    /// <summary>The key of the lock item in the ledger table.</summary>
    public string LockName { get; set; }

    /// <summary>
    /// How long the lock outlives a runner that stopped without releasing it. The lock is
    /// renewed while migrations run, so it does not limit how long they may take.
    /// </summary>
    public TimeSpan LockMaxLifetime { get; set; }

    public DynamoDBMigrationOptions()
        : this( null )
    {
    }

    public DynamoDBMigrationOptions( IMigrationActivator migrationActivator )
        : base( migrationActivator )
    {
        TableName = DefaultMigrationTable;
        LockName = DefaultLockName;
        LockMaxLifetime = TimeSpan.FromHours( 1 );
    }
}
