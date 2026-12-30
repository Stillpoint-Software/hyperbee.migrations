---
layout: default
title: SQLite reference
nav_label: Reference
description: "SQLite provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: SQLite Provider
nav_order: 4
---

# SQLite reference

## Requirements

- Nothing to install. SQLite comes with the `Microsoft.Data.Sqlite` package.
- SQLite 3.24 or later, if you replace the bundled one.
- A database file on a local disk. SQLite's file locks are unreliable on many network file systems.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddSqliteMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| TableName | `string` | `migration_ledger` | The ledger table. |
| ReplacesName | `string` | `migration_ledger_replaces` | The table with the versions that each squash replaces. |
| LockName | `string` | `migration_ledger_lock` | The lock table. |
| LockMaxLifetime | `TimeSpan` | 1 hour | How long the lock of a crashed runner blocks the next one. |

Table names can contain only letters, digits, and underscores.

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

Use a file. With `Data Source=:memory:`, every connection gets its own empty database, so the ledger is lost between commands. For a database in memory, use a shared cache, and keep one connection open for the whole run:

```
Data Source=file:migrations?mode=memory&cache=shared
```

### Pragmas

To set pragmas on every connection, register your own factory instead of calling `AddSqliteConnection`:

```csharp
services.AddSingleton<SqliteConnectionFactory>( new WalConnectionFactory( "Data Source=app.db" ) );

internal sealed class WalConnectionFactory( string connectionString )
    : SqliteConnectionFactory( connectionString )
{
    public override async Task<SqliteConnection> OpenConnectionAsync( CancellationToken cancellationToken = default )
    {
        var connection = await base.OpenConnectionAsync( cancellationToken );

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL;";
        await command.ExecuteNonQueryAsync( cancellationToken );

        return connection;
    }
}
```

## Configuration keys

`AddSqliteMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.Sqlite`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.Sqlite) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "Sqlite": {
    "ConnectionString": "Data Source=app.db"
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
dotnet Hyperbee.MigrationRunner.Sqlite.dll \
    --file ./MyApp.Migrations.dll \
    --connection "Data Source=/data/app.db"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `Sqlite:ConnectionString` |
| `--table` | `-t` | `Migrations:TableName` |

The runner exits with code 1 if a migration fails. It creates the database file if there is none at that path, so check the path first. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one row in the `migration_ledger_lock` table, with an expiry time. SQLite allows one writer at a time, but that protects a single write, not a whole run.

- **Taking it is one statement**, so two runners can't both get it.
- **It has an owner**, so a runner that lost its lock can't delete the next runner's lock.
- **The runner renews it** until its migrations finish, however long they take.
- **After a crash**, the next runner takes the lock over when it expires, at most `LockMaxLifetime` later. To release it sooner, confirm that no runner is active, then run `DELETE FROM migration_ledger_lock;`.
- **In WAL mode**, a migration that opens its own transaction and reads before it writes should call `connection.BeginTransaction()`, not `BeginTransaction( deferred: true )`. A deferred transaction fails with `database is locked` if the runner renews the lock between the read and the write.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

The provider creates three tables on the first run:

| Table | Contents |
|-------|----------|
| `migration_ledger` | One row per migration: `record_id`, `run_on`, `checksum`, `kind` |
| `migration_ledger_replaces` | One row per version that a squash replaces: `record_id`, `version` |
| `migration_ledger_lock` | At most one row: `id`, `owner`, `locked_on`, `release_on` |

Times are ISO 8601 text, in UTC.

If a table with the ledger's name already exists, the provider adds the `checksum` and `kind` columns that it lacks. The table must already have `record_id`, unique, and `run_on`.

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

A migration that runs its scripts through `SqliteResourceRunner<T>` shares one transaction with its ledger record. If a script fails, or the run is canceled, everything in that migration rolls back, tables included. The next run starts the migration from the beginning.

This doesn't cover:

- **A connection that you open yourself.** It commits separately. If the process stops between your commit and the ledger record, the next run repeats the work, so make it safe to repeat.
- **`DownAsync`, cron migrations, squash migrations, and migrations with `journal: false`.** They run without the shared transaction.

Before you migrate an important file, back it up. If the application is running, use `VACUUM INTO 'backup.db';`. If it is stopped, copy the file, and any `-wal` file next to it.

## Samples

[`runners/samples/Hyperbee.Migrations.Sqlite.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Sqlite.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates two tables with a script.
- `2000-AddSecondaryIndexes` adds indexes, a view, and a trigger with a script.
- `3000-SeedData` adds rows with parameters, from C#.
- `SqliteMigrationsHost` is the `IMigrationHost` for the squash tool.
