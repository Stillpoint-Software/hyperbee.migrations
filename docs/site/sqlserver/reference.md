---
layout: default
title: SQL Server reference
nav_label: Reference
description: "SQL Server provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: SQL Server Provider
nav_order: 4
---

# SQL Server reference

## Requirements

- SQL Server 2016 or later, or Azure SQL. CI doesn't test against Azure SQL.
- A database that exists.
- For the first run, `CREATE SCHEMA` and `CREATE TABLE` permission in the database, and `ALTER` on the ledger schema if it exists already.
- For later runs, `SELECT`, `INSERT`, `UPDATE`, and `DELETE` on the three ledger tables. Your migrations need whatever their own statements require.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddSqlServerMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| SchemaName | `string` | `migration` | The schema for the tables below. Created on the first run. |
| TableName | `string` | `ledger` | The ledger table. |
| ReplacesName | `string` | `ledger_replaces` | The table with the versions that each squash replaces. |
| LockName | `string` | `ledger_lock` | The lock table. |
| LockMaxLifetime | `TimeSpan` | 1 hour | How long the lock of a crashed runner blocks the next one. |

Names can contain only letters, digits, and underscores.

These options are the same for every provider:

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Assemblies | `IList<Assembly>` | the calling assembly | Where to look for migrations. |
| Direction | `Direction` | `Up` | `Down` calls `DownAsync` in reverse version order and removes the records. |
| ToVersion | `long` | `0` (all) | The last version to run. |
| Profiles | `IList<string>` | none | The active [profiles](../concepts.html#profiles). |
| LockingEnabled | `bool` | `true` | Take the lock before running. Turn it off only for tests that own their database. |
| ForceResume | `bool` | `false` | Run a migration again after an [interrupted run](#when-a-migration-fails). |

## Configure each connection

To set an access token, or anything else on `SqlConnection`, register your own factory instead of calling `AddSqlServerConnection`. The provider opens every connection through it.

```csharp
services.AddSingleton<SqlServerConnectionFactory>( new TokenConnectionFactory( connectionString, getToken ) );

internal sealed class TokenConnectionFactory( string connectionString, Func<string> getToken )
    : SqlServerConnectionFactory( connectionString )
{
    protected override SqlConnection CreateConnection()
    {
        var connection = base.CreateConnection();
        connection.AccessToken = getToken();
        return connection;
    }
}
```

## Configuration keys

`AddSqlServerMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.SqlServer`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.SqlServer) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "SqlServer": {
    "ConnectionString": "Server=localhost;Database=app;User ID=sa;Password=secret;TrustServerCertificate=true"
  },
  "Migrations": {
    "SchemaName": "migration",
    "TableName": "ledger",
    "ReplacesName": "ledger_replaces",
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
dotnet Hyperbee.MigrationRunner.SqlServer.dll \
    --file ./MyApp.Migrations.dll \
    --connection "Server=localhost;Database=app;User ID=sa;Password=secret;TrustServerCertificate=true"
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `SqlServer:ConnectionString` |
| `--schema` | `-s` | `Migrations:SchemaName` |
| `--table` | `-t` | `Migrations:TableName` |

The runner exits with code 1 if a migration fails. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one row in the `migration.ledger_lock` table, with an expiry time on the server's clock.

- **Taking it is one statement**, so two runners can't both get it.
- **It has an owner**, so a runner that lost its lock can't delete the next runner's lock.
- **The runner renews it** until its migrations finish, however long they take.
- **After a crash**, the next runner takes the lock over when it expires, at most `LockMaxLifetime` later. To release it sooner, confirm that no runner is active, then run `DELETE FROM migration.ledger_lock;`.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

The provider creates the schema and three tables on the first run:

| Table | Contents |
|-------|----------|
| `migration.ledger` | One row per migration: `record_id`, `run_on`, `checksum`, `kind` |
| `migration.ledger_replaces` | One row per version that a squash replaces: `record_id`, `version` |
| `migration.ledger_lock` | At most one row: `id`, `owner`, `locked_on`, `release_on` |

Record ids are case-sensitive, whatever the collation of the database.

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

A migration that runs its scripts through `SqlServerResourceRunner<T>` shares one transaction with its ledger record. If a script fails, or the run is canceled, everything in that migration rolls back, tables included. The next run starts the migration from the beginning.

This doesn't cover:

- **A connection that you open yourself.** It commits separately. If the process stops between your commit and the ledger record, the next run repeats the work, so make it safe to repeat.
- **`DownAsync`, cron migrations, squash migrations, and migrations with `journal: false`.** They run without the shared transaction. Each statement commits by itself, and a batch stops at its first error.

## Samples

[`runners/samples/Hyperbee.Migrations.SqlServer.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.SqlServer.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates a schema, two tables, and a view with a script of `GO` batches.
- `2000-AddSecondaryIndexes` adds indexes with a script.
- `3000-SeedData` adds rows with parameters, from C#.
- `SqlServerMigrationsHost` is the `IMigrationHost` for the squash tool.
