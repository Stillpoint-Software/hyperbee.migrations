---
layout: default
title: SQL Server Provider
nav_label: SQL Server
description: "Set up the SQL Server and Azure SQL provider: connection registration, options, embedded SQL files with GO batches, transactions, and locking."
section: Providers
nav_order: 5
---

# SQL Server Provider

The `Hyperbee.Migrations.Providers.SqlServer` package provides SQL Server and Azure SQL support for Hyperbee Migrations, built on `Microsoft.Data.SqlClient`. Like the Postgres and SQLite providers it defines no statement DSL: migrations are plain `.sql` files, or code migrations that use a connection factory, executed in versioned order. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.SqlServer
```

Resource files (`.sql` files) ship as embedded resources from the migration project's csproj.

## Configuration

`Microsoft.Data.SqlClient` has no data-source type to register, so this package supplies the connection factory:

```csharp
services.AddSqlServerConnection( connectionString );

services.AddSqlServerMigrations( options =>
{
    options.Assemblies.Add( typeof( CreateInitialSchema ).Assembly );
} );
```

Then resolve the runner and run it:

```csharp
var runner = app.Services.GetRequiredService<SqlServerMigrationRunner>();
await runner.RunAsync( cancellationToken );
```

The database must exist. The provider creates its own schema and tables in it, but not the database.

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| SchemaName | string | "migration" | Schema that holds the tables below. Created on first run. |
| TableName | string | "ledger" | Table holding one row per applied migration. |
| ReplacesName | string | "ledger_replaces" | Table holding the versions each squash replaces. |
| LockName | string | "ledger_lock" | Table holding the single lock row. |
| LockingEnabled | bool | true | Take the lock before running. Turn off only for tests that own their database. |
| LockMaxLifetime | TimeSpan | 1 hour | How long the lock of a dead runner blocks the next one. A running migration renews it. |

Names may contain letters, digits and underscores only.

For multi-provider hosts (e.g. SQL Server + MongoDB in the same app), resolve the typed runner `SqlServerMigrationRunner` rather than the base `MigrationRunner`. See [Multi-Provider Hosts](multi-provider-hosts.html).

### Configuring each connection

To set an access token, or anything else on `SqlConnection`, register your own factory before, or instead of, calling `AddSqlServerConnection`. The provider opens every connection through it.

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

Resource files contain standard T-SQL. `GO` on a line of its own ends a batch, as it does in `sqlcmd` and SQL Server Management Studio:

```sql
CREATE SCHEMA sales;
GO

CREATE TABLE sales.customer
(
    customer_id int IDENTITY PRIMARY KEY,
    name        nvarchar(200) NOT NULL
);
GO

CREATE VIEW sales.customer_names AS
    SELECT name FROM sales.customer;
```

- **Use `GO` where T-SQL needs a new batch.** `CREATE SCHEMA`, `CREATE VIEW`, `CREATE PROCEDURE`, `CREATE FUNCTION` and `CREATE TRIGGER` must each start one. So must a statement that uses a column added earlier in the same file.
- **`GO 5` runs the batch five times.**
- **`GO` inside a string, a comment or a quoted name is left alone.**
- **Variables end with their batch.** A variable declared before a `GO` does not exist after it.
- **Other `sqlcmd` commands do not work.** `:r`, `:setvar` and `$(name)` are sent to the server as they are.

When a batch fails, the log names the file and the line where the batch starts. The line number in SQL Server's own message counts from there.

## Resource migration example

Use `SqlServerResourceRunner<T>` to execute embedded files. `AllSqlFromAsync` runs every `.sql` and `.pql` file in the migration's folder, sorted by name. `SqlFromAsync` runs the files you name, in the order you name them.

```csharp
[Migration( 1000 )]
public class CreateInitialSchema( SqlServerResourceRunner<CreateInitialSchema> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}
```

Each batch has the connection's command timeout, which is 30 seconds unless the connection string sets `Command Timeout`. For a slow index build, pass a longer one. `TimeSpan.Zero` means no limit:

```csharp
[Migration( 2000 )]
public class AddSecondaryIndexes( SqlServerResourceRunner<AddSecondaryIndexes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "CreateIndexes.sql", TimeSpan.FromMinutes( 20 ), cancellationToken );
}
```

## Code migration example

Inject `SqlServerConnectionFactory` when the work needs parameters or control flow:

```csharp
[Migration( 3000 )]
public class SeedData( SqlServerConnectionFactory connections ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );
        await using var command = connection.CreateCommand();

        command.CommandText =
            """
            INSERT INTO sales.customer (name)
            SELECT @name
            WHERE NOT EXISTS (SELECT 1 FROM sales.customer WHERE name = @name)
            """;
        command.Parameters.AddWithValue( "@name", "First customer" );

        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

Two rules apply to a connection you open yourself:

- **Make the work safe to repeat.** Your connection commits separately from the ledger row. If the process dies between the two, the next run executes the migration again.
- **Do not use it after a resource script in the same migration.** The script keeps its locks until the migration ends, so your command can wait for them until it times out. Put the two in separate migrations.

## Transactions

Work done through `SqlServerResourceRunner` shares one connection and one transaction with the migration's ledger row. If a script fails or the run is canceled, the whole migration rolls back, tables included, and no ledger row is written. The next run starts that migration from the beginning.

This covers journaled `UpAsync` runs. `DownAsync`, cron migrations, squash bodies and migrations declared with `journal: false` run without the shared transaction. There, each statement commits by itself, and a batch stops at its first error.

### What cannot run in a script

- **A `COMMIT` or `ROLLBACK` that ends the migration's transaction.** The migration fails with a `MigrationException`. A `BEGIN TRANSACTION` with its own `COMMIT` is allowed.
- **Statements that SQL Server refuses inside a transaction**, such as `CREATE DATABASE`, `ALTER DATABASE`, `BACKUP`, and full-text index changes. Run them from a code migration, on a connection of your own.

## Locking semantics

The lock is a single row with an expiry time, read against the server's clock.

- **Taking the lock is one statement.** It inserts the row, or takes it over if its `release_on` has passed. Two runners that both see an expired lock cannot both win.
- **Each lock has an owner.** A runner that could not renew its lock cannot delete the lock of the runner that replaced it.
- **A runner that cannot get the lock skips its run.** It logs a warning and returns.
- **The lock is held until the migrations finish**, however long they take. If the runner dies, the lock expires after `LockMaxLifetime`.

To release a lock left by a crashed runner without waiting, confirm that no runner is active, then run `DELETE FROM migration.ledger_lock;`.

## Rollback

- **A failed migration** rolls back by itself, as described under [Transactions](#transactions).
- **An applied migration** is reversed by `DownAsync`. Add a script for it and run it by name. Because `AllSqlFromAsync` runs every file in the folder, name the up script too:

```csharp
[Migration( 4000 )]
public class AddCustomerNotes( SqlServerResourceRunner<AddCustomerNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "up.sql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "down.sql", cancellationToken );
}
```

`DownAsync` runs without the shared transaction, so wrap a multi-statement down script in `BEGIN TRANSACTION;` and `COMMIT;`.

## Ledger layout

`InitializeAsync` creates the schema and three tables if they do not exist:

| Table | Contents |
| --- | --- |
| `migration.ledger` | One row per applied migration: `record_id`, `run_on`, `checksum`, `kind` |
| `migration.ledger_replaces` | One row per version a squash replaces: `record_id`, `version` |
| `migration.ledger_lock` | At most one row: `id`, `owner`, `locked_on`, `release_on` |

Record ids are case-sensitive, whatever the collation of the database.

The first run needs `CREATE SCHEMA` and `CREATE TABLE` permission in the database, and `ALTER` on the schema if it exists already. Later runs need `SELECT`, `INSERT`, `UPDATE` and `DELETE` on the three tables. Your migrations need whatever their own statements require.

## Squash support

Reference `Hyperbee.Migrations.Providers.SqlServer.Squash` from the migration project, then run the CLI. See [Squashing Migrations](squashing-migrations.html).

```shell
hyperbee-migrations squash --provider sqlserver \
    --connection "Server=...;Database=...;..." \
    --range 1000-3000 --name Squash_3000 \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./Migrations --fleet-manifest ./fleet.yml \
    --output ./Resources/Squash_3000
```

The CLI builds the schema in SQL Server containers, so it needs Docker. It writes a `.sql` script with the difference between the schema before the range and after it. It then runs that script on another empty database, and refuses the squash if the two schemas differ.

- **The containers run the newest image of the live server's major version**, and SQL Server 2025 for Azure SQL. Choose another with `--provider-option image=mcr.microsoft.com/mssql/server:<tag>`. SQL Server 2016 has no image, so 2017 stands in for it.
- **Connect to the connection string that your `IMigrationHost` receives**, with `AddSqlServerConnection( context.ConnectionString )`. If the project connects to another database, the squash stops before a migration runs. It cannot see a connection that a migration opens itself.
- **Rows are not carried.** The summary names each table that the range added rows to. If a new environment needs them, write them in a `[DataMigration]` after the squash.
- **A renamed column is dropped and added.** The summary warns you if a table has rows from before the range that lose a column this way.
- **Logins and settings of the database are refused**, such as `CREATE LOGIN` and filegroups. Create them outside the migrations, or leave that migration out of the range.
- **Constraints that you did not name are found by their columns or definition**, because SQL Server gives them another name in every database.

A ledger with another name needs `schema-name` and `table-name` in the `topology:` of the fleet manifest.

## Production deployment

Run migrations inside the application, before it starts serving requests:

```csharp
var app = builder.Build();

await app.Services
    .GetRequiredService<SqlServerMigrationRunner>()
    .RunAsync( app.Lifetime.ApplicationStopping );

app.Run();
```

Or run them as a separate step with the standalone runner, [`runners/Hyperbee.MigrationRunner.SqlServer`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.SqlServer). It exits with code 1 if a migration fails, so a deployment script can stop.

- **Expect a skipped run, not an error, when another process holds the lock.** If the application must not start on an old schema, check the ledger after `RunAsync`.
- **Load migrations from configuration if they ship separately.** `Migrations:FromAssemblies` and `Migrations:FromPaths` work as they do for every provider. See [Runners](runners.html).

## Samples

[`runners/samples/Hyperbee.Migrations.SqlServer.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.SqlServer.Samples) is a complete migration project: a schema script with `GO` batches, an index script, and a code migration that seeds data.
