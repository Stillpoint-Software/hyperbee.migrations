---
layout: default
title: MySQL Provider
description: "Set up the MySQL and MariaDB provider: connection registration, options, embedded SQL files, failed migrations, and locking."
nav_order: 14
---

# MySQL Provider

The `Hyperbee.Migrations.Providers.MySql` package provides MySQL and MariaDB support for Hyperbee Migrations, built on `MySqlConnector`. Like the Postgres and SQLite providers it defines no statement DSL: migrations are plain `.sql` files, or code migrations that use a data source, executed in versioned order. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

> **A failed migration is not rolled back.** MySQL and MariaDB commit each DDL statement by itself. See [When a migration fails](#when-a-migration-fails).

> **There is no squash package for this provider yet.** `hyperbee-migrations squash` cannot generate a squash for MySQL. A squash you write by hand works. See [Squash support](#squash-support).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.MySql
```

Resource files (`.sql` files) ship as embedded resources from the migration project's csproj.

## Configuration

Register a `MySqlDataSource`, then the migrations. The provider opens every connection through the data source.

```csharp
services.AddSingleton( _ => new MySqlDataSource( connectionString ) );

services.AddMySqlMigrations( options =>
{
    options.Assemblies.Add( typeof( CreateInitialSchema ).Assembly );
    options.LockMaxLifetime = TimeSpan.FromMinutes( 15 );
} );
```

Then resolve the runner and run it:

```csharp
var runner = app.Services.GetRequiredService<MySqlMigrationRunner>();
await runner.RunAsync( cancellationToken );
```

The connection string must name a database, and that database must exist. The provider creates its tables in it. To use passwords that expire, such as cloud access tokens, build the data source with `MySqlDataSourceBuilder` and call `UsePeriodicPasswordProvider`.

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| TableName | string | "migration_ledger" | Table holding one row per applied migration. |
| ReplacesName | string | "migration_ledger_replaces" | Table holding the versions each squash replaces. |
| LockName | string | "migration_ledger_lock" | Table holding the single lock row. |
| LockingEnabled | bool | true | Take the lock before running. Turn off only for tests that own their database. |
| LockMaxLifetime | TimeSpan | 1 hour | How long a lock stays valid before another runner may take it over. |

Names may contain up to 50 letters, digits and underscores.

For multi-provider hosts (e.g. MySQL + MongoDB in the same app), resolve the typed runner `MySqlMigrationRunner` rather than the base `MigrationRunner`. See [Multi-Provider Hosts](multi-provider-hosts.html).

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

Resource files contain standard SQL, with statements separated by semicolons. Each file is sent to the server in one piece, and the server finds where each statement ends:

```sql
CREATE TABLE customer
(
    customer_id int AUTO_INCREMENT PRIMARY KEY,
    name        varchar(200) NOT NULL
);

CREATE PROCEDURE add_customer(IN customer_name varchar(200))
BEGIN
    INSERT INTO customer (name) VALUES (customer_name);
END;

CREATE INDEX ix_customer_name ON customer (name);
```

- **Leave `DELIMITER` out.** It is a command of the `mysql` client, not SQL. A procedure or trigger body needs no special treatment here.
- **Other client commands do not work either**, such as `SOURCE`.
- **User variables need a connection string setting.** For a script that uses `@name`, add `Allow User Variables=true`.
- **A file must fit in the server's `max_allowed_packet`.** Split up very large data files.

A script stops at its first error.

## Resource migration example

Use `MySqlResourceRunner<T>` to execute embedded files. `AllSqlFromAsync` runs every `.sql` and `.pql` file in the migration's folder, sorted by name. `SqlFromAsync` runs the files you name, in the order you name them. All files of one call share a connection.

```csharp
[Migration( 1000 )]
public class CreateInitialSchema( MySqlResourceRunner<CreateInitialSchema> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}
```

Each file has the connection's command timeout, which is 30 seconds unless the connection string sets `Default Command Timeout`. For a slow index build, pass a longer one. `TimeSpan.Zero` means no limit:

```csharp
[Migration( 2000 )]
public class AddSecondaryIndexes( MySqlResourceRunner<AddSecondaryIndexes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "CreateIndexes.sql", TimeSpan.FromMinutes( 20 ), cancellationToken );
}
```

## Code migration example

Inject `MySqlDataSource` when the work needs parameters or control flow:

```csharp
[Migration( 3000 )]
public class SeedData( MySqlDataSource dataSource ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );
        await using var command = connection.CreateCommand();

        command.CommandText =
            """
            INSERT INTO customer (name)
            SELECT @name FROM DUAL
            WHERE NOT EXISTS (SELECT 1 FROM customer WHERE name = @name)
            """;
        command.Parameters.AddWithValue( "@name", "First customer" );

        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

## When a migration fails

MySQL and MariaDB commit before and after every DDL statement, so a migration cannot be rolled back as a whole. Everything that ran before the error stays. To keep that from going unnoticed, the runner marks a migration as in progress before it starts, and clears the mark when it is done. If the mark is still there, the next run stops with `MigrationInterruptedException`.

To recover, compare the database with the script, finish or undo the work by hand, and follow [Troubleshooting](troubleshooting.html#symptom-migrationinterruptedexception).

These habits make it easy:

- **Change one thing per migration.** Then a failure leaves little to repair.
- **Use one `ALTER TABLE` for several changes to a table.** The statement makes all of its changes or none.
- **Mark a repeatable script `[StructuralOnly]`.** The next run then starts an interrupted migration again instead of stopping. Do this only if every statement can run twice, for example `CREATE TABLE IF NOT EXISTS`.
- **Put data changes in a transaction.** A script of only `INSERT`, `UPDATE` and `DELETE` statements can use `START TRANSACTION;` and `COMMIT;`.

An applied migration is reversed by `DownAsync`. Add a script for it and run it by name. Because `AllSqlFromAsync` runs every file in the folder, name the up script too:

```csharp
[Migration( 4000 )]
public class AddCustomerNotes( MySqlResourceRunner<AddCustomerNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "up.sql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "down.sql", cancellationToken );
}
```

## Changing a large table

On a table with many millions of rows, one `UPDATE` can hold its locks for hours, and a failure loses all of its work. Split the change into three migrations. This example replaces `first_name` and `last_name` with `full_name` while the application keeps writing.

**1. Add the new column**, and triggers that fill it when the application writes:

```sql
ALTER TABLE person ADD COLUMN full_name varchar(200) NULL;

CREATE TRIGGER person_insert BEFORE INSERT ON person FOR EACH ROW
    SET NEW.full_name = CONCAT(NEW.first_name, ' ', NEW.last_name);

CREATE TRIGGER person_update BEFORE UPDATE ON person FOR EACH ROW
    SET NEW.full_name = CONCAT(NEW.first_name, ' ', NEW.last_name);
```

**2. Copy the existing rows in batches.** The runner calls `UpAsync` until `StopAsync` returns true, and each batch commits by itself:

```csharp
[Migration( 8000 )]
public class BackfillFullName( MySqlDataSource dataSource ) : Migration, IContinuousMigration
{
    private const int BatchSize = 5000;

    private long _position;
    private long? _lastId;

    public async Task<bool> StartAsync( CancellationToken cancellationToken = default )
    {
        if ( _lastId == null )
        {
            await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );
            await using var command = new MySqlCommand( "SELECT COALESCE(MAX(id), 0) FROM person", connection );
            _lastId = Convert.ToInt64( await command.ExecuteScalarAsync( cancellationToken ) );
        }

        return true;
    }

    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );
        await using var command = new MySqlCommand(
            """
            UPDATE person SET full_name = CONCAT(first_name, ' ', last_name)
            WHERE id > @position AND id <= @position + @size AND full_name IS NULL
            """, connection );
        command.Parameters.AddWithValue( "@position", _position );
        command.Parameters.AddWithValue( "@size", BatchSize );

        await command.ExecuteNonQueryAsync( cancellationToken );
        _position += BatchSize;
    }

    public Task<bool> StopAsync( CancellationToken cancellationToken = default )
        => Task.FromResult( _position >= _lastId );
}
```

**3. Drop the old columns**, in a later release, when no running version of the application uses them:

```sql
ALTER TABLE person MODIFY COLUMN full_name varchar(200) NOT NULL;

DROP TRIGGER person_insert;
DROP TRIGGER person_update;

ALTER TABLE person DROP COLUMN first_name, DROP COLUMN last_name;
```

The first statement fails while any row is not copied, and then nothing has been dropped.

Before you run it on real data:

- **Raise `LockMaxLifetime` above the time the copy needs.** If the lock expires, a second runner stops with `MigrationInterruptedException`. It does not start a second copy.
- **To continue a copy that was stopped, set `ForceResume = true` for one run.** Finished batches stay, and `full_name IS NULL` skips them.
- **A canceled run does not throw.** `RunAsync` logs an error and returns, so check the ledger if your deployment depends on the result.
- **Walk the primary key, as above.** A loop over `WHERE full_name IS NULL LIMIT 5000` reads all finished rows again for each batch.
- **Try it on a copy of production.** How long each `ALTER TABLE` takes, and whether it blocks writes, depends on the change and the server version. Add `ALGORITHM=INPLACE, LOCK=NONE` to make the server refuse instead of blocking.

## Locking semantics

The lock is a single row with an owner and an expiry time, read against the server's clock.

- **Taking the lock is one statement.** Two runners that both find it free, or expired, cannot both win.
- **Each lock has an owner.** A runner that outlived its lock cannot release the lock of the runner that replaced it.
- **A runner that cannot get the lock skips its run.** It logs a warning and returns.
- **The lock is not renewed.** Set `LockMaxLifetime` longer than your longest run, or a second runner can start before the first finishes.

To release a lock left by a crashed runner without waiting, confirm that no runner is active, then run `UPDATE migration_ledger_lock SET owner = NULL;`.

## Ledger layout

`InitializeAsync` creates three InnoDB tables if they do not exist:

| Table | Contents |
| --- | --- |
| `migration_ledger` | One row per applied migration: `record_id`, `run_on` (UTC), `checksum`, `kind` |
| `migration_ledger_replaces` | One row per version a squash replaces: `record_id`, `version` |
| `migration_ledger_lock` | One row: `id`, `owner`, `locked_on`, `release_on` |

Record ids are case-sensitive, whatever the collation of the database.

Every run needs `CREATE`, `REFERENCES`, `SELECT`, `INSERT`, `UPDATE` and `DELETE` permission on the three tables. Your migrations need whatever their own statements require.

## Squash support

The provider has no `.Squash` package, so the `squash` command of the CLI does not support it. You can still write a squash yourself:

```csharp
[Migration( 3001, ReplacesRange = "1000-3000" )]
public class Squash_3000( MySqlResourceRunner<Squash_3000> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "Squash_3000.sql", cancellationToken );
}
```

A database that already has every replaced version records the squash without running it. Nothing checks that your script matches the original migrations, so compare the two schemas before you release it. See [Squashing Migrations](squashing-migrations.html).

## Production deployment

Run migrations inside the application, before it starts serving requests:

```csharp
var app = builder.Build();

await app.Services
    .GetRequiredService<MySqlMigrationRunner>()
    .RunAsync( app.Lifetime.ApplicationStopping );

app.Run();
```

Or run them as a separate step with the standalone runner, [`runners/Hyperbee.MigrationRunner.MySql`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.MySql). It exits with code 1 if a migration fails, so a deployment script can stop.

- **Expect a skipped run, not an error, when another process holds the lock.** If the application must not start on an old schema, check the ledger after `RunAsync`.
- **Load migrations from configuration if they ship separately.** `Migrations:FromAssemblies` and `Migrations:FromPaths` work as they do for every provider. See [Runners](runners.html).

## Samples

[`runners/samples/Hyperbee.Migrations.MySql.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.MySql.Samples) is a complete migration project: a schema script that can run twice, an index script, and a code migration that seeds data.
