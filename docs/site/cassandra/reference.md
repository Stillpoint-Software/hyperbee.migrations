---
layout: default
title: Cassandra reference
nav_label: Reference
description: "Cassandra provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: Cassandra Provider
nav_order: 4
---

# Cassandra reference

## Requirements

- Cassandra 4.0 or later, or ScyllaDB.
- A majority of the ledger's replicas must be up. With three replicas in each of two data centers, that is four of six.
- For the first run, a role that can create the ledger keyspace and tables. If they exist, `SELECT` and `MODIFY` on them are enough. Your migrations need whatever their own statements require.

### ScyllaDB

The provider creates its keyspace without tablets, because many ScyllaDB versions can't combine tablets with lightweight transactions. If you create the keyspace yourself, do the same:

```sql
CREATE KEYSPACE migration
    WITH replication = {'class': 'NetworkTopologyStrategy', 'replication_factor': 3}
    AND tablets = {'enabled': false};
```

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddCassandraMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Keyspace | `string` | `migration` | The keyspace for the ledger and the lock. Give each application its own. |
| TableName | `string` | `ledger` | The ledger table. |
| LockName | `string` | `ledger_lock` | The lock table. |
| LockMaxLifetime | `TimeSpan` | 1 hour | How long the lock of a crashed runner blocks the next one. |

These options are the same for every provider:

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Assemblies | `IList<Assembly>` | the calling assembly | Where to look for migrations. |
| Direction | `Direction` | `Up` | `Down` calls `DownAsync` in reverse version order and removes the records. |
| ToVersion | `long` | `0` (all) | The last version to run. |
| Profiles | `IList<string>` | none | The active [profiles](../concepts.html#profiles). |
| LockingEnabled | `bool` | `true` | Take the lock before running. Turn it off only for tests that own their database. |
| ForceResume | `bool` | `false` | Run a migration again after an [interrupted run](#when-a-migration-fails). |

## Connection strings

The standalone runner and the squash tool take a connection string. `CassandraClusterFactory.Create` turns the same string into a cluster in your own code:

```
Contact Points=cassandra-1,cassandra-2;Port=9042;Username=migrator;Password=secret;Ssl=true
```

Only `Contact Points` is required. `Default Keyspace` and `Cluster Name` are also accepted.

## Configuration keys

`AddCassandraMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.Cassandra`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.Cassandra) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "Cassandra": {
    "ConnectionString": "Contact Points=localhost"
  },
  "Migrations": {
    "Keyspace": "migration",
    "TableName": "ledger",
    "Lock": {
      "Enabled": true,
      "Name": "ledger_lock",
      "MaxLifetime": 3600
    },
    "FromPaths": ["./MyApp.Migrations.dll"]
  }
}
```

`MaxLifetime` is in seconds. Command-line flags override the file:

```shell
dotnet Hyperbee.MigrationRunner.Cassandra.dll \
    --file ./MyApp.Migrations.dll \
    --connection "Contact Points=localhost"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `Cassandra:ConnectionString` |
| `--keyspace` | `-k` | `Migrations:Keyspace` |
| `--table` | `-t` | `Migrations:TableName` |

The runner exits with code 1 if a migration fails. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one row in the `migration.ledger_lock` table, written with a lightweight transaction.

- **Two runners can't both get it**, also in different data centers.
- **It has an owner**, so a runner that lost its lock can't release the next runner's lock.
- **The runner renews it** until its migrations finish, however long they take.
- **After a crash**, Cassandra removes the row after `LockMaxLifetime`. The clocks of the runners don't matter. To release the lock sooner, confirm that no runner is active, then run this with your own names:

```sql
DELETE FROM migration.ledger_lock WHERE id = 'lock' IF EXISTS;
```

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

The provider creates what is missing on the first run:

- **The keyspace**, with three replicas in each data center, or one for each node where there are fewer. Create it yourself if you want other replication, or before you add nodes to a small cluster.
- **The ledger table**, with one row per migration: `record_id`, `run_on`, `checksum`, `kind`, and `replaces`.
- **The lock table.**

**For the very first run, start one runner.** Two nodes that create the same table at the same moment can end up with different versions of it.

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

Cassandra can't undo a schema change, so a migration that stops partway leaves its earlier changes in place. The runner puts an in-progress mark in the ledger before each migration, and the next run stops with `MigrationInterruptedException` if it finds one.

1. Check what the migration changed before it stopped, and correct it if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add `[StructuralOnly]` to its class. The runner then runs it again without asking. Do this only if every statement can run twice, as with `IF NOT EXISTS`.

## Samples

[`runners/samples/Hyperbee.Migrations.Cassandra.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Cassandra.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates a keyspace and two tables with a script.
- `2000-AddSecondaryIndexes` adds indexes with a script.
- `3000-SeedData` adds rows from C#.
- `CassandraMigrationsHost` is the `IMigrationHost` for the squash tool.
