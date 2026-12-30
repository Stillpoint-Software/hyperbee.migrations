namespace Hyperbee.Migrations.Providers.Postgres;

public class PostgresMigrationOptions : MigrationOptions
{
    public const string DefaultSchema = "migration";
    public const string DefaultMigrationTable = "ledger";
    public const string DefaultLockTable = "ledger_lock";

    public string SchemaName { get; set; }
    public string TableName { get; set; }
    public string LockName { get; set; }
    /// <summary>
    /// How long the lock outlives a runner that stopped without releasing it. The lock is
    /// renewed while migrations run, so it does not limit how long they may take.
    /// </summary>
    public TimeSpan LockMaxLifetime { get; set; }

    public PostgresMigrationOptions()
    : this( null )
    {
    }

    public PostgresMigrationOptions( IMigrationActivator migrationActivator )
    : base( migrationActivator )
    {
        SchemaName = DefaultSchema;
        TableName = DefaultMigrationTable;
        LockName = DefaultLockTable;

        LockMaxLifetime = TimeSpan.FromHours( 1 );
    }

    public void Deconstruct( out string schemaName, out string tableName, out string lockName )
    {
        schemaName = SchemaName;
        tableName = TableName;
        lockName = LockName;
    }
}
