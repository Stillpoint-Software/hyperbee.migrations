namespace Hyperbee.Migrations.Providers.Cassandra;

/// <summary>Options for the Cassandra and ScyllaDB provider.</summary>
public class CassandraMigrationOptions : MigrationOptions
{
    public const string DefaultKeyspace = "migration";
    public const string DefaultMigrationTable = "ledger";
    public const string DefaultLockName = "ledger_lock";

    /// <summary>
    /// The keyspace of the ledger and the lock. It is created when it does not exist, with up to
    /// three replicas in each data center.
    /// </summary>
    public string Keyspace { get; set; }

    /// <summary>The ledger table. One row per applied migration.</summary>
    public string TableName { get; set; }

    /// <summary>The lock table.</summary>
    public string LockName { get; set; }

    /// <summary>
    /// How long the lock outlives a runner that stopped without releasing it. The lock is
    /// renewed while migrations run, so it does not limit how long they may take.
    /// </summary>
    public TimeSpan LockMaxLifetime { get; set; }

    public CassandraMigrationOptions()
        : this( null )
    {
    }

    public CassandraMigrationOptions( IMigrationActivator migrationActivator )
        : base( migrationActivator )
    {
        Keyspace = DefaultKeyspace;
        TableName = DefaultMigrationTable;
        LockName = DefaultLockName;
        LockMaxLifetime = TimeSpan.FromHours( 1 );
    }
}
