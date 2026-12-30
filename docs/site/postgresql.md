---
layout: default
title: PostgreSQL Provider
description: "Set up the provider for PostgreSQL, CockroachDB, and YugabyteDB: data source registration, options, embedded SQL files, transactions, locking, rollback, and squash support."
nav_order: 13
---

# PostgreSQL Provider

The `Hyperbee.Migrations.Providers.Postgres` package provides PostgreSQL support for Hyperbee Migrations. Unlike the document-store providers, the Postgres provider does not define a custom statement DSL -- migrations are written as plain `.sql` files (or as code migrations against `NpgsqlDataSource`) and executed in versioned order. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.Postgres
```

Resource files (`.sql` files) ship as embedded resources from the migration project's csproj. The provider targets PostgreSQL 14+. It also works with [CockroachDB and YugabyteDB](#cockroachdb-and-yugabytedb), with weaker protection when a migration fails.

## Configuration

Register the Npgsql data source and the migration services with the DI container:

```csharp
services.AddNpgsqlDataSource( connectionString );

services.AddPostgresMigrations( options =>
{
    options.SchemaName     = "migration";    // default
    options.TableName      = "ledger";       // default
    options.LockingEnabled = true;           // default
} );
```

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| SchemaName | string | "migration" | Schema holding the ledger and lock tables. Created on first run if it does not exist. |
| TableName | string | "ledger" | Table holding `MigrationRecord` rows (`record_id`, `run_on`, `checksum`, `kind`, `replaces`). |
| LockingEnabled | bool | true | Take the distributed lock before running. Turn it off only for tests that own their database. |
| LockName | string | "ledger_lock" | Table name (under `SchemaName`) holding the single-row lock record. |
| LockMaxLifetime | TimeSpan | 1 hour | How long the lock of a dead runner blocks the next one. A running migration renews it. |

For multi-provider hosts (e.g. PostgreSQL + MongoDB in the same app), resolve the typed runner `PostgresMigrationRunner` rather than the base `MigrationRunner`. See [Multi-Provider Hosts](multi-provider-hosts.html) for the registration and invocation pattern.

## Resource layout

A migration's resources live in a folder named after the migration class (or version). Each `.sql` file inside that folder is an executable resource. There is no `statements.json` wrapper -- the file IS the statement (or batch of statements).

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
  <None Remove="Resources\1000-CreateInitialSchema\CreateSchema.sql" />
  <None Remove="Resources\2000-AddSecondaryIndexes\CreateIndexes.sql" />
</ItemGroup>

<ItemGroup>
  <EmbeddedResource Include="Resources\1000-CreateInitialSchema\CreateSchema.sql" />
  <EmbeddedResource Include="Resources\2000-AddSecondaryIndexes\CreateIndexes.sql" />
</ItemGroup>
```

The `<None Remove>` entries prevent MSBuild from including the same file twice (once as content, once as embedded resource).

## Statement format

The Postgres provider does not define a statement grammar. Resource files are plain `.sql` containing standard PostgreSQL syntax. Each file may contain one or more statements separated by semicolons; the entire file is sent to the server as a single `NpgsqlCommand.CommandText`.

Use idempotent guards (`IF NOT EXISTS`, `IF EXISTS`, `ON CONFLICT DO NOTHING`) where it makes sense -- a partial failure mid-file leaves the prior statements applied and the ledger does not record the migration as succeeded, so the next run will re-execute the whole file.

Example (`Resources/1000-CreateInitialSchema/CreateSchema.sql`):

```sql
-- Create the sample schema and tables
CREATE SCHEMA IF NOT EXISTS sample;

CREATE TABLE IF NOT EXISTS sample.users
(
    user_id      SERIAL PRIMARY KEY,
    name         TEXT,
    email        TEXT NOT NULL,
    active       BOOLEAN NOT NULL DEFAULT false,
    role         TEXT,
    created_date TIMESTAMP WITH TIME ZONE NOT NULL
);

CREATE TABLE IF NOT EXISTS sample.products
(
    product_id   SERIAL PRIMARY KEY,
    name         TEXT,
    category     TEXT,
    price        NUMERIC(10,2),
    active       BOOLEAN NOT NULL DEFAULT false,
    created_date TIMESTAMP WITH TIME ZONE NOT NULL
);
```

For arbitrary parameterized SQL or multi-statement coordination, prefer a code migration (see below) over packing logic into a `.sql` resource.

## Code migration example

Inject `NpgsqlDataSource` to interact with PostgreSQL directly when the operation needs parameter binding, server-side cursors, or interleaved control flow:

```csharp
[Migration( 3000 )]
public class SeedData( NpgsqlDataSource dataSource, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        logger.LogInformation( "Seeding data via code migration" );

        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );

        await using var cmd = new NpgsqlCommand(
            @"INSERT INTO sample.users (name, email, active, role, created_date)
              VALUES (@name, @email, @active, @role, @created_date)
              ON CONFLICT DO NOTHING",
            connection );

        cmd.Parameters.AddWithValue( "name",         "Admin User" );
        cmd.Parameters.AddWithValue( "email",        "admin@example.com" );
        cmd.Parameters.AddWithValue( "active",       true );
        cmd.Parameters.AddWithValue( "role",         "admin" );
        cmd.Parameters.AddWithValue( "created_date", DateTimeOffset.Parse( "2024-01-01T00:00:00Z" ) );

        await cmd.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

## Resource migration example

Use `PostgresResourceRunner<T>` to execute embedded `.sql` files. `AllSqlFromAsync` runs every `.sql` file in the migration's resource folder (sorted by name); `SqlFromAsync` runs a specific subset.

```csharp
[Migration( 1000 )]
public class CreateInitialSchema( PostgresResourceRunner<CreateInitialSchema> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 2000 )]
public class AddSecondaryIndexes( PostgresResourceRunner<AddSecondaryIndexes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( ["CreateIndexes.sql"], cancellationToken );
}
```

## Locking semantics

The provider uses a single-row lock table under `SchemaName` as a distributed lock (provider-native locking). Acquisition is a single `INSERT ... ON CONFLICT DO UPDATE ... WHERE release_on < NOW()` statement: it inserts the row when none exists, takes the row over when `release_on` is in the past (logging `Lock expired on ...` as a warning), and raises `MigrationLockUnavailableException` when the lock is live. Because the check and the write are one statement, only one of several runners that find an expired lock can take it over. Release deletes only the row that the same acquisition wrote, so a runner that could not renew its lock cannot remove its successor's. The runner renews `release_on` until its migrations finish, however long they take. If the runner dies, the lock expires after `LockMaxLifetime` and the next runner takes it over.

The lock table and the ledger table both live under `SchemaName` and are created during `InitializeAsync` if they do not exist. The lock implementation is intentionally application-level (a single-row table with TTL semantics) rather than `pg_advisory_lock` so its semantics match the other providers and the lock state is visible through `SELECT * FROM <schema>.<lock_table>` for ops debugging.

## CockroachDB and YugabyteDB

Both speak the PostgreSQL protocol, so you use this same package and the same registration. Every pull request is tested against both.

**The difference is what happens when a migration fails.** PostgreSQL rolls the whole migration back. These two do not reliably roll back DDL such as `CREATE TABLE`, so the provider does not run your migration in a transaction there. Instead:

- The runner marks the migration as in progress before it starts, and removes the mark when it succeeds.
- If the migration fails, its earlier statements may stay in the database, and the next run stops with `MigrationInterruptedException`. See [how to recover](troubleshooting.html#symptom-migrationinterruptedexception).
- **Write scripts that can run twice.** Use `IF NOT EXISTS` and `ON CONFLICT DO NOTHING`, and keep each migration small.

One more limit: **on YugabyteDB, DDL in one session can make DDL in another fail** with error `40001`. The provider retries its own setup, but not your migrations. Avoid other schema changes while migrations run.

## Rollback

> This section is about PostgreSQL. CockroachDB and YugabyteDB do not roll a failed migration back. See [CockroachDB and YugabyteDB](#cockroachdb-and-yugabytedb).

On PostgreSQL, work done through `PostgresResourceRunner` shares one connection and one transaction with the migration's ledger row. If a script fails or the run is canceled, the whole migration rolls back and no ledger row is written. This covers journaled `UpAsync` runs. `DownAsync`, cron migrations, squash bodies, and migrations declared with `journal: false` run without the shared transaction.

To undo a migration that was already applied:

- **Reversible by code migration.** Override `DownAsync` and run the inverse SQL (`DROP TABLE`, `DROP INDEX`, parameterized `DELETE`).
- **Reversible by paired SQL files.** Add a sibling `*_down.sql` per up file and call `runner.SqlFromAsync(["create_users_down.sql"], ct)` from `DownAsync`.

`AllSqlFromAsync` runs every `.sql` file in the folder, so name the up file too when the folder also has a down file.

Two rules follow from the shared transaction:

- **Don't put `BEGIN` or `COMMIT` in an up script.** The transaction is already open, and a `COMMIT` ends it early.
- **Run `CREATE INDEX CONCURRENTLY` and `VACUUM` from a code migration.** They can't run inside a transaction. A connection that you open from `NpgsqlDataSource` is outside the shared one, and it commits separately from the ledger row, so make the work safe to repeat.

## Squash support

`hyperbee-migrations squash --provider postgres` turns a range of migrations into one `.sql` file. The file holds:

- **Only what the range adds.** A new database runs the migrations before the range first, then the squash. When the range starts at your first migration, the file holds the whole schema.
- **The schema, as `pg_dump --schema-only` writes it,** and the position of each sequence that the range moved.
- **Not the migration ledger.** The runner creates that.

Before anything is written, the squash is applied to a new database, and the result must match the original migrations exactly. If it does not, the command fails and shows the difference.

Run the file as one command from the squash migration:

```csharp
[Migration( 3001, Replaces = new long[] { 1000, 2000, 3000 } )]
public class Squash_3001( PostgresResourceRunner<Squash_3001> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "Squash_3001.sql", cancellationToken );
}
```

What to watch for:

- **Rows are not carried over.** When a new database needs rows that the range inserted, insert them in a `[DataMigration]` after the squash.
- **Changing an earlier object is refused.** If the range alters or drops something that an earlier migration created, start the range at or before that migration.
- **`CREATE INDEX CONCURRENTLY` and functions with a `BEGIN ATOMIC` body are refused.**

### On CockroachDB and YugabyteDB

The command is the same, also `--provider postgres`. It sees which database it is connected to, and uses containers of that database.

- **A squash fits one database and release.** One for CockroachDB 26.4 does not fit PostgreSQL, YugabyteDB, or CockroachDB 26.3.
- **CockroachDB:** the containers run the version of your server. The schema comes from `SHOW CREATE`, because there is no `pg_dump`.
- **YugabyteDB:** the containers run `yugabytedb/yugabyte:2025.2.9.1-b3`. For another release, name its image: `--provider-option image=yugabytedb/yugabyte:<tag>`. The command stops if the release does not match your server.
- **The first run is slower,** because it downloads the image and starts up to four containers.

The Roslyn-based `PostgresMigrationSourceScanner` enforces the `[DataMigration]` / `[StructuralOnly]` annotation requirement for migrations using `NpgsqlCommand` writes outside the structural DDL surface.

See [Squashing migrations](squashing-migrations.html) for the cross-provider squash CLI + workflow.

## Production deployment

The companion runner project (`runners/Hyperbee.MigrationRunner.Postgres`) is the recommended deployment shape. It binds the same `Migrations:*` configuration keys used by the in-process runner and is published as a Docker image alongside the other Hyperbee runners. See [Runners](runners.html) for CLI flags, the standard `appsettings.json` layout, and the `Migrations:FromAssemblies` / `Migrations:FromPaths` discovery shape.

A typical environment configuration:

```json
{
  "ConnectionStrings": {
    "Migrations": "Host=postgres.internal;Database=app;Username=migrator;Password=..."
  },
  "Migrations": {
    "SchemaName":     "migration",
    "TableName":      "ledger",
    "LockingEnabled": true,
    "FromAssemblies": ["Acme.App.Migrations"]
  }
}
```

## Samples

`runners/samples/Hyperbee.Migrations.Postgres.Samples` ships sample migrations covering both resource and code patterns:

- `1000-CreateInitialSchema` -- `AllSqlFromAsync` running `CreateSchema.sql` (`CREATE SCHEMA` plus two `CREATE TABLE` statements)
- `2000-AddSecondaryIndexes` -- `AllSqlFromAsync` running `CreateIndexes.sql`
- `3000-SeedData` -- code-migration pattern using `NpgsqlDataSource` with parameterized inserts and `ON CONFLICT DO NOTHING` for idempotency
