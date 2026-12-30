---
layout: default
title: Cassandra Provider
nav_label: Cassandra
description: "Set up the Apache Cassandra and ScyllaDB provider: client registration, options, CQL scripts, failed migrations, locking, and squash."
section: Providers
nav_order: 1
---

# Cassandra Provider

The `Hyperbee.Migrations.Providers.Cassandra` package provides Apache Cassandra and ScyllaDB support for Hyperbee Migrations, built on `CassandraCSharpDriver`. Migrations are `.cql` scripts, or code migrations that use the driver. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

> **A failed migration is not rolled back.** Cassandra cannot undo a schema change. See [When a migration fails](#when-a-migration-fails).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.Cassandra
```

## Configuration

Register an `ISession`, then the migrations:

```csharp
services.AddSingleton<ICluster>( _ => Cluster.Builder().AddContactPoint( "cassandra-1" ).Build() );
services.AddSingleton( provider => provider.GetRequiredService<ICluster>().Connect() );

services.AddCassandraMigrations( options =>
{
    options.Keyspace = "myapp_migrations";
    options.Assemblies.Add( typeof( CreateUsers ).Assembly );
} );
```

Then resolve the runner and run it:

```csharp
var runner = app.Services.GetRequiredService<CassandraMigrationRunner>();
await runner.RunAsync( cancellationToken );
```

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Keyspace | string | "migration" | Keyspace of the ledger and the lock. |
| TableName | string | "ledger" | Table holding one row per applied migration. |
| LockName | string | "ledger_lock" | Table holding the lock. |
| LockingEnabled | bool | true | Take the lock before running. Turn off only for tests that own their database. |
| LockMaxLifetime | TimeSpan | 1 hour | How long the lock of a dead runner blocks the next one. A running migration renews it. |

**Give each application its own `Keyspace`** when several share a cluster. With the same one, they would share a lock and read each other's records.

### Connection strings

The standalone runner and the squash CLI take a connection string. `CassandraClusterFactory.Create` turns the same string into a cluster in your own code:

```
Contact Points=cassandra-1,cassandra-2;Port=9042;Username=migrator;Password=...;Ssl=true
```

Only `Contact Points` is required. `Default Keyspace` and `Cluster Name` are also accepted.

## CQL scripts

A migration's scripts live in a folder named `{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    1-tables.cql
    2-indexes.cql
```

Mark each file `EmbeddedResource` in the project file, and tell the resource runner where the folder is, once per assembly:

```csharp
using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "Acme.App.Migrations.Resources" )]
```

`AllCqlFromAsync` runs every script in the folder, sorted by name. `CqlFromAsync` runs the ones you name, in that order.

```csharp
[Migration( 1000 )]
public class CreateUsers( CassandraResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllCqlFromAsync( cancellationToken );
}
```

- **Write the keyspace in front of every name**, as in `shop.users`. `USE` is refused, because it would change the keyspace of your application's session.
- **Commands of `cqlsh`** such as `COPY` or `SOURCE` do not work. They are not CQL.
- **After each schema change, the runner waits until all nodes that are up have it.** Two changes that overtake each other can leave nodes with different schemas.
- **An index on an existing table is filled after the statement returns.** Queries that use it can fail or miss rows until then.
- **A statement may take as long as the driver allows**, 12 seconds by default. Both methods have an overload with a `timeout`.
- **Statements use the consistency level of your session**, which the driver sets to `LOCAL_ONE`. If a migration writes rows that must survive the loss of a node, set `QUORUM` in the `QueryOptions` of the cluster.

## Code migration example

Inject `ISession` when the work needs control flow:

```csharp
[Migration( 2000 )]
[DataMigration]
public class SeedUsers( ISession session ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => session.ExecuteAsync( new SimpleStatement(
            "INSERT INTO shop.users (id, email) VALUES (?, ?)", 1, "admin@example.com" ) );
}
```

## When a migration fails

Everything that ran before the error stays. To keep that from going unnoticed, the runner marks a migration as in progress before it starts, and clears the mark when it is done. If the mark is still there, the next run stops with `MigrationInterruptedException`.

To recover, finish or undo the work by hand and follow [Troubleshooting](troubleshooting.html#symptom-migrationinterruptedexception).

- **Change one thing per migration.** Then a failure leaves little to repair.
- **Write `IF NOT EXISTS` and `IF EXISTS`, and mark the migration `[StructuralOnly]`.** The next run then starts an interrupted migration again.

## Long-running migrations

A migration may change a large table in small batches for as long as it needs. This one fills a new column, one page at a time:

```csharp
[Migration( 3000 )]
[DataMigration]
public class BackfillFullName( ISession session ) : Migration, IContinuousMigration
{
    private byte[] _position;
    private bool _done;

    public Task<bool> StartAsync( CancellationToken cancellationToken = default ) => Task.FromResult( true );

    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var page = await session.ExecuteAsync( new SimpleStatement(
                "SELECT id, first_name, last_name, full_name, WRITETIME(first_name) AS t1, WRITETIME(last_name) AS t2 FROM shop.users" )
            .SetAutoPage( false ).SetPageSize( 100 ).SetPagingState( _position ) );

        foreach ( var row in page.Where( row => row.GetValue<string>( "full_name" ) == null ) )
        {
            // As old as the values it is made of, so whatever the application writes wins.
            await session.ExecuteAsync( new SimpleStatement(
                "UPDATE shop.users USING TIMESTAMP ? SET full_name = ? WHERE id = ?",
                Math.Max( row.GetValue<long>( "t1" ), row.GetValue<long>( "t2" ) ),
                $"{row.GetValue<string>( "first_name" )} {row.GetValue<string>( "last_name" )}",
                row.GetValue<int>( "id" ) ) );
        }

        _position = page.PagingState;
        _done = _position == null;
    }

    public Task<bool> StopAsync( CancellationToken cancellationToken = default ) => Task.FromResult( _done );
}
```

The example expects every row to have both names.

- **First release an application that writes both the old columns and the new one.** A row that an older version changes during the copy would keep an old `full_name`.
- **No other runner starts in that time.** The lock is renewed until the migrations finish.
- **To continue a migration that was stopped, set `ForceResume = true` for one run.** Finished rows stay, so write the migration to skip them, as this one does.
- **A canceled run does not throw.** `RunAsync` logs an error and returns, so check the ledger if your deployment depends on the result.

## Locking semantics

The lock is one row with an owner, written with a lightweight transaction.

- **Two runners cannot both take it**, also in different data centers.
- **Each lock has an owner.** A runner that could not renew its lock cannot release the lock of the runner that replaced it.
- **A runner that cannot get the lock skips its run.** It logs a warning and returns.
- **The lock is held until the migrations finish**, however long they take. If the runner dies, Cassandra removes the row after `LockMaxLifetime`. The clocks of the runners do not matter.
- **A majority of the ledger's replicas must be up.** With three replicas in each of two data centers, that is four of six.

To release a lock left by a crashed runner without waiting, confirm that no runner is active, then run this with your own names:

```sql
DELETE FROM migration.ledger_lock WHERE id = 'lock' IF EXISTS;
```

## Ledger layout

`InitializeAsync` creates what is missing:

- The keyspace, with three replicas in each data center, or one for each node where there are fewer. **Create it yourself if you want other replication, or before you add nodes to a small cluster.**
- The ledger table, with `record_id`, `run_on`, `checksum`, `kind` and `replaces`, and the lock table.

**For the very first run, start one runner.** Two nodes that create the same table at the same moment can end up with different versions of it.

A role that may only `SELECT` and `MODIFY` is enough when the keyspace and both tables exist. Your migrations need whatever their own statements require.

### ScyllaDB

The provider creates its keyspace without tablets, because many ScyllaDB versions cannot combine tablets with lightweight transactions. If you create the keyspace yourself, do the same:

```sql
CREATE KEYSPACE migration
    WITH replication = {'class': 'NetworkTopologyStrategy', 'replication_factor': 3}
    AND tablets = {'enabled': false};
```

## Squash support

Reference `Hyperbee.Migrations.Providers.Cassandra.Squash` from the migration project, then run the CLI. See [Squashing Migrations](squashing-migrations.html).

```shell
hyperbee-migrations squash --provider cassandra \
    --connection "Contact Points=cassandra-1" \
    --range 1000-3000 --name Squash_3000 \
    --assembly ./bin/Release/net10.0/Acme.App.Migrations.dll \
    --scan-source ./ --fleet-manifest ./fleet.yml --output ./Resources
```

The CLI builds the schema in single-node containers, so it needs Docker. It writes a `.cql` script with the difference between the schema before the range and after it, runs that script on another empty server, and refuses the squash if the schemas do not match.

- **Name the server and the data center that you use**, if they are not `cassandra:5.0` and `datacenter1`: `--provider-option image=scylladb/scylla:2025.1 --provider-option datacenter=eu-west`. An image whose name contains `scylla` is started as ScyllaDB.
- **A range that replicates to several data centers by name cannot be squashed**, because the container has only one. Create such keyspaces outside the migrations.
- **Connect to the connection string that your `IMigrationHost` receives**, with `CassandraClusterFactory.Create( context.ConnectionString )`. If the registered session is connected to another server, the squash stops before a migration runs. It cannot see a connection that a migration opens itself.
- **Rows are not carried.** The summary names each table that the range added rows to. If a new environment needs them, write them in a `[DataMigration]` after the squash.
- **Some changes are refused**, because Cassandra cannot make them in place: another primary key, clustering order or column type on a table that an earlier migration created, or changed fields of a type. Start the range at or before the migration that creates it.
- **Table options that have their default value are left out**, so the script stays short.
- **Roles, permissions and triggers are not supported.** Leave them out of the range.

If the ledger is not `migration.ledger`, name it in the fleet manifest:

```yaml
fleet:
  - name: production
    connection: "Contact Points=cassandra-1"
    topology:
      keyspace: myapp_migrations
      table-name: ledger
```

## Production deployment

Run migrations inside the application, before it starts serving requests, or as a separate step with the standalone runner, [`runners/Hyperbee.MigrationRunner.Cassandra`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.Cassandra). It exits with code 1 if a migration fails, so a deployment script can stop. See [Runners](runners.html).

## Samples

[`runners/samples/Hyperbee.Migrations.Cassandra.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Cassandra.Samples) is a complete migration project: a script that creates tables, a script that adds indexes, and a code migration that seeds rows.
