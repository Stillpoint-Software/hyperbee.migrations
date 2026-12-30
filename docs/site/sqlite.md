---
layout: default
title: SQLite Provider
description: "Set up the SQLite provider: connection registration, options, embedded SQL files, transactions, foreign keys, locking, and squash support."
nav_order: 14
---

# SQLite Provider

The `Hyperbee.Migrations.Providers.Sqlite` package provides SQLite support for Hyperbee Migrations, built on `Microsoft.Data.Sqlite`. Like the Postgres provider it defines no statement DSL: migrations are plain `.sql` files, or code migrations that use a connection factory, executed in versioned order. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.Sqlite
```

Resource files (`.sql` files) ship as embedded resources from the migration project's csproj. SQLite itself ships inside the `Microsoft.Data.Sqlite` package, so there is no server to install.

## Configuration

`Microsoft.Data.Sqlite` has no data-source type and no DI extension, so this package supplies the connection factory:

```csharp
services.AddSqliteConnection( connectionString );

services.AddSqliteMigrations( options =>
{
    options.Assemblies.Add( typeof( CreateInitialSchema ).Assembly );
} );
```

Then resolve the runner and run it:

```csharp
var runner = app.Services.GetRequiredService<SqliteMigrationRunner>();
await runner.RunAsync( cancellationToken );
```

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| TableName | string | "migration_ledger" | Table holding one row per applied migration. |
| ReplacesName | string | "migration_ledger_replaces" | Table holding the versions each squash replaces. |
| LockName | string | "migration_ledger_lock" | Table holding the single lock row. |
| LockingEnabled | bool | true | Take the lock before running. Turn off only for tests that own their database file. |
| LockMaxLifetime | TimeSpan | 1 hour | How long the lock of a dead runner blocks the next one. A running migration renews it. |

Table names may contain letters, digits and underscores only. There is no `SchemaName` option, because SQLite has no schemas: the database file is the namespace. Change the table names if they would collide with application tables in the same file.

For multi-provider hosts (e.g. SQLite + PostgreSQL in the same app), resolve the typed runner `SqliteMigrationRunner` rather than the base `MigrationRunner`. See [Multi-Provider Hosts](multi-provider-hosts.html).

### Connection strings

Point the connection string at a file. A bare `Data Source=:memory:` does **not** work: every connection gets its own private, empty database, so the ledger disappears between commands. For an in-memory database, use a shared cache and keep one connection open for the whole run:

```
Data Source=file:migrations?mode=memory&cache=shared
```

### Pragmas

To apply connection-scoped pragmas, register your own factory before, or instead of, calling `AddSqliteConnection`. The provider opens every connection through it.

```csharp
services.AddSingleton<SqliteConnectionFactory>( new WalConnectionFactory( connectionString ) );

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

In WAL mode, a migration that opens its own transaction and reads before it writes should call `connection.BeginTransaction()`, not `BeginTransaction( deferred: true )`. A deferred transaction fails with `database is locked` if the lock is renewed between the read and the write.

## Resource layout

A migration's resources live in a folder named `{version}-{ClassName}`. Each `.sql` file inside it is an executable resource. `.pql` files are accepted too, and mean the same thing here.

```
Resources/
  1000-CreateInitialSchema/
    CreateSchema.sql
  2000-AddSecondaryIndexes/
    CreateIndexes.sql
```

Mark each file `EmbeddedResource` in the project file:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\1000-CreateInitialSchema\CreateSchema.sql" />
  <EmbeddedResource Include="Resources\2000-AddSecondaryIndexes\CreateIndexes.sql" />
</ItemGroup>
```

Then tell the resource runner where that folder is, once per assembly. Without the attribute it looks in the migration class's own namespace.

```csharp
using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "Acme.App.Migrations.Resources" )]
```

## Statement format

Resource files contain standard SQLite syntax. Each file may hold several statements separated by semicolons.

Example (`Resources/1000-CreateInitialSchema/CreateSchema.sql`):

```sql
CREATE TABLE users
(
    user_id      INTEGER PRIMARY KEY,
    name         TEXT NOT NULL,
    email        TEXT NOT NULL,
    created_date TEXT NOT NULL
);

CREATE TABLE orders
(
    order_id     INTEGER PRIMARY KEY,
    user_id      INTEGER NOT NULL REFERENCES users (user_id) ON DELETE CASCADE,
    total        NUMERIC NOT NULL
);
```

Scripts run inside a transaction, which rules out a few statements. See [What cannot run in a script](#what-cannot-run-in-a-script).

## Resource migration example

Use `SqliteResourceRunner<T>` to execute embedded files. `AllSqlFromAsync` runs every `.sql` and `.pql` file in the migration's folder, sorted by name. `SqlFromAsync` runs the files you name, in the order you name them.

```csharp
[Migration( 1000 )]
public class CreateInitialSchema( SqliteResourceRunner<CreateInitialSchema> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 2000 )]
public class AddSecondaryIndexes( SqliteResourceRunner<AddSecondaryIndexes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( ["CreateIndexes.sql"], cancellationToken );
}
```

## Code migration example

Inject `SqliteConnectionFactory` when the work needs parameters or control flow:

```csharp
[Migration( 3000 )]
public class SeedData( SqliteConnectionFactory connections ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );
        await using var command = connection.CreateCommand();

        command.CommandText =
            """
            INSERT INTO users (user_id, name, email, created_date)
            VALUES (@id, @name, @email, @created)
            ON CONFLICT DO NOTHING
            """;
        command.Parameters.AddWithValue( "@id", 1 );
        command.Parameters.AddWithValue( "@name", "Admin User" );
        command.Parameters.AddWithValue( "@email", "admin@example.com" );
        command.Parameters.AddWithValue( "@created", "2026-01-01T00:00:00Z" );

        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

Two rules apply to a connection you open yourself:

- **Make the work safe to repeat.** Your connection commits separately from the ledger row. If the process dies between the two, the next run executes the migration again.
- **Do not use it after a resource script in the same migration.** The script holds SQLite's only write lock until the migration ends, so your write fails with `database is locked`. Put the two in separate migrations.

## Transactions

Work done through `SqliteResourceRunner` shares one connection and one transaction with the migration's ledger row. If a script fails or the run is canceled, the whole migration rolls back, tables included, and no ledger row is written. The next run starts that migration from the beginning.

This covers journaled `UpAsync` runs. `DownAsync`, cron migrations, squash bodies and migrations declared with `journal: false` run without the shared transaction.

### What cannot run in a script

- **`BEGIN` and `COMMIT`.** The transaction is already open, and SQLite does not nest them.
- **`VACUUM`.** SQLite refuses it inside a transaction. Run it outside your migrations.
- **`PRAGMA foreign_keys`.** SQLite ignores it inside a transaction, without an error. Set it on the connection instead.

### Rebuilding a table that others reference

> **This can delete data.** `Microsoft.Data.Sqlite` ships SQLite with foreign keys **on**. Dropping a table deletes its rows first, so rows in any table that references it with `ON DELETE CASCADE` are deleted too.

SQLite's `ALTER TABLE` is limited, so many changes mean creating a new table, copying the rows, dropping the old table and renaming the new one. Turning foreign keys off inside the script has no effect. Turn them off for the migration connection:

```csharp
services.AddSqliteConnection( "Data Source=app.db;Foreign Keys=False" );
```

End the script with a check, and review its result in a test: `PRAGMA foreign_key_check;` lists rows whose parent is missing.

## Locking semantics

The lock is a single row with an expiry time. SQLite allows one writer at a time, but that protects one write, not a whole run, so the lock is still needed when two processes share a file.

- **Taking the lock is one statement.** It inserts the row, or takes it over if its `release_on` has passed. Two runners that both see an expired lock cannot both win.
- **Each lock has an owner.** A runner that could not renew its lock cannot delete the lock of the runner that replaced it.
- **A runner that cannot get the lock skips its run.** It logs a warning and returns. If the first runner is in the middle of a write, the second waits up to the connection's `Default Timeout` (30 seconds) before it skips.
- **The lock is held until the migrations finish**, however long they take. If the runner dies, the lock expires after `LockMaxLifetime`.

To release a lock left by a crashed runner without waiting, confirm that no runner is active, then run `DELETE FROM migration_ledger_lock;`.

Keep the database on a local disk. SQLite's file locks are unreliable on many network file systems.

## Rollback

- **A failed migration** rolls back by itself, as described under [Transactions](#transactions).
- **An applied migration** is reversed by `DownAsync`. Add a script for it and run it by name. Because `AllSqlFromAsync` runs every file in the folder, name the up script too:

```csharp
[Migration( 4000 )]
public class AddUserNotes( SqliteResourceRunner<AddUserNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "up.sql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "down.sql", cancellationToken );
}
```

`DownAsync` runs without the shared transaction, so wrap a multi-statement down script in `BEGIN;` and `COMMIT;`.

## Ledger layout

`InitializeAsync` creates three tables if they do not exist:

| Table | Contents |
| --- | --- |
| `migration_ledger` | One row per applied migration: `record_id`, `run_on`, `checksum`, `kind` |
| `migration_ledger_replaces` | One row per version a squash replaces: `record_id`, `version` |
| `migration_ledger_lock` | At most one row: `id`, `owner`, `locked_on`, `release_on` |

Times are stored as ISO 8601 UTC text.

### Adopting an existing ledger

If a table with the configured name already exists, `InitializeAsync` adds the `checksum` and `kind` columns it lacks. The table must already have `record_id`, unique, and `run_on`. Existing rows count as applied only if their ids match this library's convention, `record.{version}.{class-name}` in lower case, so rename them first if they do not.

## Squash support

Add the squash package to the migration project, and `hyperbee-migrations squash --provider sqlite` can collapse a range of migrations into one:

```shell
dotnet add package Hyperbee.Migrations.Providers.Sqlite.Squash
```

> The CLI is not published as a NuGet tool. Build it from the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):
> `dotnet run --project runners/Hyperbee.Migrations.Cli -- squash ...`. The examples on this page write that as
> `hyperbee-migrations squash ...`.

```shell
hyperbee-migrations squash \
    --provider sqlite \
    --connection "Data Source=app.db" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/Acme.App.Migrations.dll \
    --scan-source ./src/Acme.App.Migrations \
    --fleet-manifest ./fleet.yml
```

It needs no Docker. Each scratch database is a temp file that is deleted afterwards. `--connection` names an existing database; it is opened only to record the SQLite version and text encoding.

The migration project must also expose one `IMigrationHost`. The [sample](#samples) has one to copy.

### What the generated file contains

- **Only what the range changed.** A fresh install runs the migrations before the range first, then the squash. When the range starts at your first migration, the file holds the whole schema.
- **Tables, indexes, views, triggers and virtual tables**, as SQLite recorded them.
- **`AUTOINCREMENT` counters, `user_version` and `application_id`**, when the range changed them.
- **Not the ledger, lock or replaces tables.** The runner creates those.

Before anything is written, the squash is applied to a second empty database, and the result must match the original migrations exactly. If it does not, the command fails and shows the difference.

### What to watch for

- **Rows are not carried over.** If the range inserted data, the summary lists the tables and row counts. When a fresh install needs that data, insert it in a `[DataMigration]` after the squash.
- **Altering an earlier table is refused.** If the range changes a table that an earlier migration created, start the range at or before the migration that created it.

### The squash migration

Embed the generated file, and run it like any other script:

```csharp
[Migration( 3001, Replaces = new long[] { 1000, 2000, 3000 } )]
public class Squash_3001( SqliteResourceRunner<Squash_3001> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "Squash_3001.sql", cancellationToken );
}
```

A database that already has every replaced version records the squash without running it. See [Squashing Migrations](squashing-migrations.html) for the full workflow, including the fleet manifest. In the manifest, set `table-name` under an environment's `topology` if its ledger table is not `migration_ledger`.

## Production deployment

Run migrations inside the application, before it starts serving requests:

```csharp
var app = builder.Build();

await app.Services
    .GetRequiredService<SqliteMigrationRunner>()
    .RunAsync( app.Lifetime.ApplicationStopping );

app.Run();
```

Or run them as a separate step with the standalone runner, [`runners/Hyperbee.MigrationRunner.Sqlite`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.Sqlite):

```shell
dotnet Hyperbee.MigrationRunner.Sqlite.dll \
    --file ./Acme.App.Migrations.dll \
    --connection "Data Source=/data/app.db"
```

The runner exits with code 1 if a migration fails, so a deployment script can stop. It creates the database file if none exists at that path, so check the path first.

- **Back up the file first.** With the application stopped, copy the database file along with any `-wal` file beside it. With it running, use `VACUUM INTO 'backup.db';`.
- **Expect a skipped run, not an error, when another process holds the lock.** If the application must not start on an old schema, check the ledger after `RunAsync`.
- **Load migrations from configuration if they ship separately.** `Migrations:FromAssemblies` and `Migrations:FromPaths` work as they do for every provider. See [Runners](runners.html).

## Samples

[`runners/samples/Hyperbee.Migrations.Sqlite.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Sqlite.Samples) is a complete migration project: a schema script, indexes with a view and a trigger, a code migration that seeds data, and the `IMigrationHost` the squash command needs. Every pull request applies it with the standalone runner and squashes it.
