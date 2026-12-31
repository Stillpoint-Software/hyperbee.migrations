---
layout: default
title: DynamoDB reference
nav_label: Reference
description: "DynamoDB provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: DynamoDB Provider
nav_order: 4
---

# DynamoDB reference

## Requirements

- An AWS account, or DynamoDB Local. CI tests against DynamoDB Local, not against AWS.
- These permissions on the ledger table: `DescribeTable`, `CreateTable`, `GetItem`, `BatchGetItem`, `Scan`, `PutItem`, `UpdateItem`, and `DeleteItem`. If you create the table yourself, `CreateTable` isn't needed.
- For your migrations, whatever their own statements require. Table statements also use `DescribeTable`, and `UPDATE TIME TO LIVE` uses `DescribeTimeToLive`.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddDynamoDBMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| TableName | `string` | `migration_ledger` | The table for the ledger and the lock. Give each application its own. |
| LockName | `string` | `ledger_lock` | The key of the lock item in that table. |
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

The standalone runner and the squash tool take a connection string. `DynamoDBClientFactory.Create` turns the same string into a client in your own code. Every key is optional:

| Key | Meaning |
|-----|---------|
| `Region` | The AWS region, such as `us-east-1`. |
| `ServiceUrl` | An address to use instead of AWS, such as `http://localhost:8000` for DynamoDB Local. |
| `Profile` | A named profile from your AWS configuration files. |
| `AccessKey`, `SecretKey` | Fixed credentials. DynamoDB Local accepts any value. |

Whatever you leave out comes from the usual AWS places, such as environment variables or the role of the machine.

## Configuration keys

`AddDynamoDBMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.DynamoDB`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.DynamoDB) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "DynamoDB": {
    "ConnectionString": "Region=us-east-1"
  },
  "Migrations": {
    "TableName": "migration_ledger",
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
dotnet Hyperbee.MigrationRunner.DynamoDB.dll \
    --file ./MyApp.Migrations.dll \
    --connection "Region=us-east-1"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `DynamoDB:ConnectionString` |

| `--table` | `-t` | `Migrations:TableName` |

The runner exits with code 1 if a migration fails. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one item in the ledger table, with an expiry time.

- **Taking it is one conditional write**, so two runners can't both get it.
- **It has an owner**, so a runner that lost its lock can't release the next runner's lock.
- **The runner renews it** until its migrations finish, however long they take.
- **After a crash**, the next runner takes the lock over when it expires, at most `LockMaxLifetime` later. To release it sooner, confirm that no runner is active, then delete the item with the key `ledger_lock` from the ledger table.
- **Expiry uses the clocks of the runners**, because DynamoDB has none to compare with. Machines whose clocks differ by more than half of `LockMaxLifetime` could take a lock that is still in use, so don't set it to a few seconds.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

The provider creates the ledger table on the first run, with on-demand billing. Its partition key is `record_id`. Each migration has one item, with `run_on`, `kind`, and where they apply `checksum` and `replaces`. The lock item has `owner`, `locked_on`, and `release_on`.

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

DynamoDB can't undo a table change, so a migration that stops partway leaves its earlier changes in place. The runner puts an in-progress mark in the ledger before each migration, and the next run stops with `MigrationInterruptedException` if it finds one.

1. Check what the migration changed before it stopped, and correct it if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a script has only table statements, add `[StructuralOnly]` to the migration class. The runner then runs it again without asking, and the statements that are done are passed over.

## Samples

[`runners/samples/Hyperbee.Migrations.DynamoDB.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.DynamoDB.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates two tables with a script.
- `2000-AddSecondaryIndexes` adds an index and a time to live with a script.
- `3000-SeedData` writes items from C#.
- `DynamoDBMigrationsHost` is the `IMigrationHost` for the squash tool.
