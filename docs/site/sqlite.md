---
layout: default
title: SQLite Provider
nav_order: 14
---

# SQLite Provider

The `Hyperbee.Migrations.Providers.Sqlite` package provides SQLite support for Hyperbee Migrations, built on `Microsoft.Data.Sqlite`. Like the Postgres provider it defines no statement DSL -- migrations are written as plain `.sql` files, or as code migrations against the connection factory, and executed in versioned order. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.md).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.Sqlite
```

Resource files (`.sql` files) ship as embedded resources from the migration project's csproj.

## Configuration

`Microsoft.Data.Sqlite` ships no data-source type and no DI extension of its own, so unlike every other provider there is no consumer-registered client to pick up. The package supplies the connection factory instead:

```csharp
services.AddSqliteConnection( connectionString );

services.AddSqliteMigrations( options =>
{
    options.TableName       = "migration_ledger";           // default
    options.LockName        = "migration_ledger_lock";      // default
    options.ReplacesName    = "migration_ledger_replaces";  // default
    options.LockingEnabled  = true;
    options.LockMaxLifetime = TimeSpan.FromHours( 1 );
} );
```

To apply connection-scoped pragmas -- `journal_mode`, `busy_timeout`, `foreign_keys` -- register your own subclass instead of calling `AddSqliteConnection`:

```csharp
services.AddSingleton( new WalConnectionFactory( connectionString ) );

internal sealed class WalConnectionFactory( string connectionString )
    : SqliteConnectionFactory( connectionString )
{
    public override async Task<SqliteConnection> OpenConnectionAsync( CancellationToken ct = default )
    {
        var connection = await base.OpenConnectionAsync( ct );

        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000;";
        await command.ExecuteNonQueryAsync( ct );

        return connection;
    }
}
```

There is no `SchemaName` option. SQLite has no schemas: the database file named by the connection string is the namespace. Set `TableName`, `LockName` and `ReplacesName` if the ledger must share a file with application tables.

## Connection strings

Point the connection string at a file. A bare `Data Source=:memory:` does **not** work: every connection gets its own private, empty database, so the ledger disappears between commands. For an in-memory database, use a shared cache and keep one connection open for the whole run:

```
Data Source=file:migrations?mode=memory&cache=shared
```

## Ledger layout

Three tables, created idempotently by `InitializeAsync`:

| Table | Purpose |
| --- | --- |
| `migration_ledger` | One row per applied migration: `record_id`, `run_on`, `checksum`, `kind` |
| `migration_ledger_replaces` | One row per (squash record, replaced version) pair, indexed on `version` |
| `migration_ledger_lock` | At most one row, id 1, with `owner`, `locked_on` and `release_on` |

SQLite has no array type, so the `Replaces` set that Postgres keeps in a `bigint[]` column is normalized into its own table here. Transitive squash reconciliation then becomes an indexed join rather than an array-overlap scan.

Timestamps are stored as round-trip ISO-8601 UTC text, which sorts in the same order chronologically as lexicographically.

### Adopting an existing ledger

If a table with the configured name already exists -- a hand-written runner's journal, for instance -- `InitializeAsync` adds the `checksum` and `kind` columns it lacks, gated on `PRAGMA table_info`. SQLite cannot add a `CHECK` constraint to an existing table without rebuilding it, so an adopted table gets `kind` without the domain check; the library validates the `Kind`/`Replaces` invariant on every read and write regardless.

## Locking

The lock table holds a single row with an expiry, taken over by the next runner once `release_on` has passed. SQLite serializes writers within one database, but that guarantee is per write, not per run -- two processes can still interleave whole migrations -- so the lock remains load-bearing rather than merely consistent with the other providers.

Two details differ from the Postgres provider, both of which matter when runners overlap:

- **Acquisition is a single statement.** An `INSERT ... ON CONFLICT (id) DO UPDATE ... WHERE release_on < @now` inserts the row when the table is empty and takes it over only when the stored expiry has already passed. Zero rows affected means a live lock, which raises `MigrationLockUnavailableException`. Reading the row and then writing it as separate statements would let two runners that both read an expired row each decide to take it over.
- **Each acquisition carries an `owner` token**, and release is `DELETE ... WHERE id = 1 AND owner = @owner`. A runner that outlived its own lock therefore cannot delete the row its successor has taken over.

Release runs from a synchronous `Dispose`, but it still opens its connection through `SqliteConnectionFactory.OpenConnectionAsync`, so a subclass's pragmas apply to it like any other connection.

## Transaction-scoped apply

SQLite is transactional for DDL and DML alike, so the provider implements `ITransactionalRecordStore`. The migration body and its journal write share one connection and one transaction: an interrupted migration rolls back to leave neither partial schema nor a ledger row, and no in-flight sentinel is needed.

## Squashing

Squash **code generation** is not implemented for SQLite. The ledger primitives transitive squash reconciliation needs are implemented, so a ledger containing `Kind=Squash` rows reconciles correctly, but there is no SQLite snapshot strategy, statement splitter, classifier or topology signature, so `hyperbee-migrations squash` has no SQLite provider to dispatch to. Keep applying migrations individually. See [Squashing Migrations](squashing-migrations.md).
