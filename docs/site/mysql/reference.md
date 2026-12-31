---
layout: default
title: MySQL reference
nav_label: Reference
description: "MySQL provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: MySQL Provider
nav_order: 4
---

# MySQL reference

## Requirements

- MySQL 8.0 or later, or MariaDB 10.6 or later.
- A database that exists.
- For every run, `CREATE`, `REFERENCES`, `SELECT`, `INSERT`, `UPDATE`, and `DELETE` permission on the three ledger tables. Your migrations need whatever their own statements require.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddMySqlMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| TableName | `string` | `migration_ledger` | The ledger table. |
| ReplacesName | `string` | `migration_ledger_replaces` | The table with the versions that each squash replaces. |
| LockName | `string` | `migration_ledger_lock` | The lock table. |
| LockMaxLifetime | `TimeSpan` | 1 hour | How long the lock of a crashed runner blocks the next one. |

Names can contain up to 50 letters, digits, and underscores.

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

`AddMySqlMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.MySql`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.MySql) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "MySql": {
    "ConnectionString": "Server=localhost;Database=app;User ID=root;Password=secret"
  },
  "Migrations": {
    "TableName": "migration_ledger",
    "ReplacesName": "migration_ledger_replaces",
    "Lock": {
      "Enabled": true,
      "Name": "migration_ledger_lock",
      "MaxLifetime": 3600
    },
    "FromPaths": ["./MyApp.Migrations.dll"]
  }
}
```

`MaxLifetime` is in seconds. Command-line flags override the file:

```shell
dotnet Hyperbee.MigrationRunner.MySql.dll \
    --file ./MyApp.Migrations.dll \
    --connection "Server=localhost;Database=app;User ID=root;Password=secret"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `MySql:ConnectionString` |

| `--table` | `-t` | `Migrations:TableName` |

The runner exits with code 1 if a migration fails. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one row in the `migration_ledger_lock` table, with an expiry time on the server's clock.

- **Taking it is one statement**, so two runners can't both get it.
- **It has an owner**, so a runner that lost its lock can't release the next runner's lock.
- **The runner renews it** until its migrations finish, however long they take.
- **After a crash**, the next runner takes the lock over when it expires, at most `LockMaxLifetime` later. To release it sooner, confirm that no runner is active, then run `UPDATE migration_ledger_lock SET owner = NULL;`.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

The provider creates three InnoDB tables on the first run:

| Table | Contents |
|-------|----------|
| `migration_ledger` | One row per migration: `record_id`, `run_on` (UTC), `checksum`, `kind` |
| `migration_ledger_replaces` | One row per version that a squash replaces: `record_id`, `version` |
| `migration_ledger_lock` | One row: `id`, `owner`, `locked_on`, `release_on` |

Record ids are case-sensitive, whatever the collation of the database.

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

MySQL and MariaDB commit before and after every schema change, so a migration that stops partway leaves its earlier changes in place. The runner puts an in-progress mark in the ledger before each migration, and the next run stops with `MigrationInterruptedException` if it finds one.

1. Check what the migration changed before it stopped, and correct it if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add `[StructuralOnly]` to its class. The runner then runs it again without asking. Do this only if every statement can run twice, for example `CREATE TABLE IF NOT EXISTS`.

A canceled run leaves the mark too. If the script is in a `SLEEP()` at that moment, MySQL ends the `SLEEP()` without an error, and the script goes on.

## Samples

[`runners/samples/Hyperbee.Migrations.MySql.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.MySql.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates two tables with a script that can run twice.
- `2000-AddSecondaryIndexes` adds indexes with a script.
- `3000-SeedData` adds rows with parameters, from C#.
- `MySqlMigrationsHost` is the `IMigrationHost` for the squash tool.
