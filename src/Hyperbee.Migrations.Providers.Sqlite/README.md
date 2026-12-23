# Hyperbee.Migrations.Providers.Sqlite

The SQLite provider for [Hyperbee.Migrations](https://github.com/Stillpoint-Software/hyperbee.migrations) -- a versioned, journaled migration framework for .NET. Built on `Microsoft.Data.Sqlite`.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.Sqlite
```

## Quick start

```csharp
using Hyperbee.Migrations.Providers.Sqlite;

var builder = WebApplication.CreateBuilder( args );

// Microsoft.Data.Sqlite has no data-source type, so the provider supplies the
// connection factory. Register your own SqliteConnectionFactory subclass instead
// to apply pragmas on every connection the runner opens.
builder.Services.AddSqliteConnection( builder.Configuration.GetConnectionString( "Migrations" ) );

builder.Services.AddSqliteMigrations( opts =>
{
    opts.TableName      = "migration_ledger";  // default
    opts.LockingEnabled = true;
} );

var app = builder.Build();

using ( var scope = app.Services.CreateScope() )
{
    // Single-provider hosts can resolve the base MigrationRunner.
    // For multi-provider hosts (ADR-0023), resolve SqliteMigrationRunner directly.
    var runner = scope.ServiceProvider.GetRequiredService<MigrationRunner>();
    await runner.RunAsync( app.Lifetime.ApplicationStopping );
}

app.Run();
```

A migration uses raw `.sql` files via `SqliteResourceRunner`:

```csharp
[Migration( 20260101_001 )]
public class CreateUsersTable( SqliteResourceRunner<CreateUsersTable> runner ) : Migration
{
    public override Task UpAsync( CancellationToken ct = default )
        => runner.AllSqlFromAsync( ct );
}
```

The companion file `Resources/20260101_001_CreateUsersTable.sql` ships in the assembly via `<EmbeddedResource>`.

## Connection strings

Point the connection string at a file. A bare `Data Source=:memory:` does **not** work: every connection gets its own private, empty database, so the ledger disappears between commands. For an in-memory database, use a shared cache and keep one connection open for the whole run:

```
Data Source=file:migrations?mode=memory&cache=shared
```

## How this provider differs from Postgres

| | Postgres | SQLite |
| --- | --- | --- |
| Ledger namespace | `SchemaName` + table | the database file; no schemas, so no `SchemaName` option |
| `Replaces` storage | `bigint[]` column, GIN array-overlap query | child table `migration_ledger_replaces`, indexed join |
| Lock | lock table, expired-lock takeover | same table shape plus an `owner` token; acquisition is one `ON CONFLICT ... WHERE release_on < now` statement and release is scoped to the owner |
| Transaction-scoped apply | yes | yes |
| Squash code generation | `pg_dump` snapshot strategy | **not implemented** |

`IntersectWithSquashedAsync` -- the ledger primitive transitive squash reconciliation needs -- *is* implemented, so a ledger written by another tool that contains `Kind=Squash` rows reconciles correctly. What is missing is the generation side: there is no SQLite snapshot strategy, statement splitter, classifier or topology signature, so `hyperbee-migrations squash` has no SQLite provider to dispatch to.

## Documentation

For configuration reference, resource layout and operational guidance, see:

**https://stillpoint-software.github.io/hyperbee.migrations/sqlite.html**
