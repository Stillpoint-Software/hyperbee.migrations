---
layout: default
title: MongoDB reference
nav_label: Reference
description: "MongoDB provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: MongoDB Provider
nav_order: 4
---

# MongoDB reference

## Requirements

- MongoDB 6.0 or later, as a replica set or a single server.
- A user that can read and write the ledger database, and change the databases that your migrations use.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddMongoDBMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| DatabaseName | `string` | `migration` | The database for the ledger and the lock. |
| CollectionName | `string` | `ledger` | The collection for the ledger and the lock. |
| LockName | `string` | `ledger` | The name of the lock in messages. |
| LockMaxLifetime | `TimeSpan` | 1 hour | When another runner may take over the lock. |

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

`AddMongoDBMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.MongoDB`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.MongoDB) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "MongoDb": {
    "ConnectionString": "mongodb://localhost:27017"
  },
  "Migrations": {
    "DatabaseName": "migration",
    "CollectionName": "ledger",
    "Lock": {
      "Enabled": true,
      "Name": "ledger_lock",
      "MaxLifetime": 3600
    },
    "FromPaths": ["./MyApp.Migrations.dll"]
  }
}
```

`MaxLifetime` is in seconds. **The file in the repository sets `Lock:Enabled` to `false`.** Set it to `true` if more than one runner can start at the same time.

Command-line flags override the file:

```shell
dotnet Hyperbee.MigrationRunner.MongoDB.dll \
    --file ./MyApp.Migrations.dll \
    --connection "mongodb://localhost:27017"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `MongoDb:ConnectionString` |
| `--database` | `-d` | `Migrations:DatabaseName` |
| `--collection` | `-v` | `Migrations:CollectionName` |

The runner logs a failed migration and still exits with code 0, so a pipeline has to check the log. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one document in the ledger collection, with an expiry time.

- **Taking it is one operation**, so two runners can't both get it.
- **It has an owner**, so a runner that lost its lock can't delete the next runner's lock.
- **It is not renewed.** Set `LockMaxLifetime` longer than your longest run, or a second runner can start before the first one finishes.
- **After a crash**, the next runner takes the lock over when it expires. To release it sooner, confirm that no runner is active, then run `db.ledger.deleteOne({ _id: 1 })` in the ledger database.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

Each migration has one document in `migration.ledger`. It holds the id, the time that the migration ran, a checksum, the kind of record, and the versions that a squash replaces. MongoDB creates the database and the collection with the first document.

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

The MongoDB provider can't undo a group of schema changes, so a migration that stops partway leaves its earlier changes in place. The runner puts an in-progress mark in the ledger before each migration, and the next run stops with `MigrationInterruptedException` if it finds one.

1. Check what the migration changed before it stopped, and correct it if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add `[StructuralOnly]` to its class. The runner then runs it again without asking.

Seed documents are inserted, not replaced. Give them an `_id`, so that a repeated run fails with a duplicate key instead of adding a second copy.

## Samples

[`runners/samples/Hyperbee.Migrations.MongoDB.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.MongoDB.Samples) is a complete migration project:

- `1000-CreateInitialSchema` inserts users and products from JSON files.
- `2000-AddSecondaryIndexes` creates indexes with a script.
- `3000-SeedData` inserts documents from C#.
- `MongoDBMigrationsHost` is the `IMigrationHost` for the squash tool.
