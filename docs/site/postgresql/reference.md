---
layout: default
title: PostgreSQL reference
nav_label: Reference
description: "PostgreSQL provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: PostgreSQL Provider
nav_order: 4
---

# PostgreSQL reference

## Requirements

- PostgreSQL 14 or later.
- A role that can create the ledger schema and tables, and that owns them. The provider adds missing columns to an older ledger.

```sql
GRANT CREATE ON DATABASE app TO migrations_role;
```

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddPostgresMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| SchemaName | `string` | `migration` | The schema for the ledger and lock tables. |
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



## Configuration keys

`AddPostgresMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.Postgres`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.Postgres) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "Postgresql": {
    "ConnectionString": "Host=localhost;Database=app;Username=postgres;Password=secret"
  },
  "Migrations": {
    "SchemaName": "migration",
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

`MaxLifetime` is in seconds. **The file in the repository sets `Lock:Enabled` to `false`.** Set it to `true` if more than one runner can start at the same time.

Command-line flags override the file:

```shell
dotnet Hyperbee.MigrationRunner.Postgres.dll \
    --file ./MyApp.Migrations.dll \
    --connection "Host=localhost;Database=app;Username=postgres;Password=secret"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `Postgresql:ConnectionString` |
| `--schema` | `-s` | `Migrations:SchemaName` |
| `--table` | `-t` | `Migrations:TableName` |

The runner logs a failed migration and still exits with code 0, so a pipeline has to check the log. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one row in the `ledger_lock` table, with an expiry time.

- **Taking it is one statement**, so two runners can't both get it.
- **The runner renews it** until its migrations finish, however long they take.
- **After a crash**, the next runner takes the lock over when it expires, at most `LockMaxLifetime` later. To release it sooner, confirm that no runner is active, then run `DELETE FROM migration.ledger_lock;`.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

The provider creates the schema and both tables on the first run. The `migration.ledger` table has these columns:

| Column | Type | Contents |
|--------|------|----------|
| `record_id` | `varchar(255)` | The id of the migration. Primary key. |
| `run_on` | `timestamp` | When it ran. |
| `checksum` | `text` | A checksum of the migration. |
| `kind` | `smallint` | A normal migration, a squash, or another kind of record. |
| `replaces` | `bigint[]` | The versions that a squash replaces. |

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

This section is about PostgreSQL. CockroachDB and YugabyteDB do not roll a failed migration back. See [CockroachDB and YugabyteDB](../postgresql.html#cockroachdb-and-yugabytedb).

A migration that runs its scripts through `PostgresResourceRunner<T>` shares one transaction with its ledger record. If a script fails, or the run is canceled, everything in that migration rolls back, tables included. The next run starts the migration from the beginning.

This doesn't cover:

- **A connection that you open yourself.** It commits separately. If the process stops between your commit and the ledger record, the next run repeats the work, so make it safe to repeat.
- **`DownAsync`, cron migrations, squash migrations, and migrations with `journal: false`.** They run without the shared transaction.

## Samples

[`runners/samples/Hyperbee.Migrations.Postgres.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Postgres.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates a schema and two tables with a script.
- `2000-AddSecondaryIndexes` adds indexes with a script.
- `3000-SeedData` adds rows with parameters, from C#.
- `PostgresMigrationsHost` is the `IMigrationHost` for the squash tool.
