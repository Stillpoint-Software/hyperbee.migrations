---
layout: default
title: Aerospike reference
nav_label: Reference
description: "Aerospike provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: Aerospike Provider
nav_order: 4
---

# Aerospike reference

## Requirements

- Aerospike 6 or later.
- A namespace that allows records that expire. In `aerospike.conf`, set `nsup-period` to more than 0:

  ```
  namespace test {
      nsup-period 120
  }
  ```

  In Docker, start the server with `-e DEFAULT_TTL=86400`. Without this, the lock fails with `Error 22: FORBIDDEN_OP`.
- Both `IAsyncClient` and `IAerospikeClient` in the container.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddAerospikeMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Namespace | `string` | `test` | The namespace for the ledger and the lock. |
| MigrationSet | `string` | `SchemaMigrations` | The set for the ledger and the lock. |
| LockName | `string` | `migration_lock` | The key of the lock record. |
| LockExpireInterval | `TimeSpan` | 60 seconds | When the lock expires if the runner stops renewing it. |
| LockRenewInterval | `TimeSpan` | 30 seconds | How often the runner renews the lock. It must be shorter than `LockExpireInterval`. |
| LockMaxLifetime | `TimeSpan` | 1 hour | When the runner stops renewing the lock. |

These options are the same for every provider:

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Assemblies | `IList<Assembly>` | the calling assembly | Where to look for migrations. |
| Direction | `Direction` | `Up` | `Down` calls `DownAsync` in reverse version order and removes the records. |
| ToVersion | `long` | `0` (all) | The last version to run. |
| Profiles | `IList<string>` | none | The active [profiles](../concepts.html#profiles). |
| LockingEnabled | `bool` | `true` | Take the lock before running. Turn it off only for tests that own their database. |
| ForceResume | `bool` | `false` | Run a migration again after an [interrupted run](#when-a-migration-fails). |



## Configuration keys

`AddAerospikeMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.Aerospike`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.Aerospike) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "Aerospike": {
    "ConnectionString": "localhost:3000"
  },
  "Migrations": {
    "Namespace": "test",
    "MigrationSet": "SchemaMigrations",
    "Lock": {
      "Enabled": true,
      "Name": "migration_lock",
      "MaxLifetime": 3600
    },
    "FromPaths": ["./MyApp.Migrations.dll"]
  }
}
```

`MaxLifetime` is in seconds. **The file in the repository sets `Lock:Enabled` to `false`.** Set it to `true` if more than one runner can start at the same time.

Command-line flags override the file:

```shell
dotnet Hyperbee.MigrationRunner.Aerospike.dll \
    --file ./MyApp.Migrations.dll \
    --connection "localhost:3000"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `Aerospike:ConnectionString` |
| `--namespace` | `-n` | `Migrations:Namespace` |
| `--set` | `-s` | `Migrations:MigrationSet` |

The runner logs a failed migration and still exits with code 0, so a pipeline has to check the log. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one record in the ledger set. It expires unless the runner renews it.

- **Only one runner can create the record**, so two runners can't both get the lock.
- **The runner renews it** every `LockRenewInterval`, for at most `LockMaxLifetime`. After that, the runner logs a critical message and stops renewing, but **the migration goes on**. Set `LockMaxLifetime` longer than your longest run, or a second runner can start before the first one finishes.
- **After a crash**, the lock expires within `LockExpireInterval`. To release it sooner, confirm that no runner is active, then delete the record with the key `migration_lock`.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

Each migration has one record in the `SchemaMigrations` set. The key is the id of the migration.

| Bin | Contents |
|-----|----------|
| `Name` | The id of the migration. |
| `ExecutedAt` | When it ran, in Unix seconds. |
| `Checksum` | A checksum of the migration. |
| `Kind` | A normal migration, a squash, or another kind of record. |
| `Replaces` | The versions that a squash replaces. |

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

The Aerospike provider can't undo a group of schema changes, so a migration that stops partway leaves its earlier changes in place. The runner puts an in-progress mark in the ledger before each migration, and the next run stops with `MigrationInterruptedException` if it finds one.

1. Check what the migration changed before it stopped, and correct it if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add `[StructuralOnly]` to its class. The runner then runs it again without asking.

Indexes and seed records are safe to repeat: `CREATE INDEX` skips an index that exists, and seed records replace the bins of an existing record.

## Samples

[`runners/samples/Hyperbee.Migrations.Aerospike.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Aerospike.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates indexes with a script, and writes users from JSON files.
- `2000-AddSecondaryIndexes` adds more indexes, users, and products.
- `3000-SeedData` uses the client from C#.
- `AerospikeMigrationsHost` is the `IMigrationHost` for the squash tool.
