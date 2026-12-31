---
layout: default
title: SQL Server resource migrations
nav_label: Resource migrations
description: "Run embedded SQL Server scripts as migrations: folders, project file, script format, and undo scripts."
parent: SQL Server Provider
nav_order: 1
---

# SQL Server resource migrations

A resource migration runs `.sql` files that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the SQL Server details.

## Folder and project file

Give each migration a folder named `{version}-{ClassName}`:

```
MyApp/
  Migrations/
    CreateUsers.cs
    AddUserNotes.cs
  Resources/
    1000-CreateUsers/
      01-Tables.sql
      02-Indexes.sql
    3000-AddUserNotes/
      up.sql
      down.sql
```

Embed the files:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\**\*.sql" />
</ItemGroup>
```

Name the folder once per assembly. The value is the project's root namespace, plus `Resources`:

```csharp
using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "MyApp.Resources" )]
```

Without the attribute, the provider looks in the namespace of the migration class.

## Run every script in the folder

`AllSqlFromAsync` runs all `.sql` files in the folder, sorted by name. It also runs `.pql` files, which are the same thing here.

```csharp
using Hyperbee.Migrations.Providers.SqlServer.Resources;

[Migration( 1000 )]
public class CreateUsers( SqlServerResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}
```

## Run scripts by name

`SqlFromAsync` runs the files that you name, in that order:

```csharp
await runner.SqlFromAsync( ["01-Tables.sql", "02-Indexes.sql"], cancellationToken );
```

Each batch has the connection's command timeout, which is 30 seconds unless the connection string sets `Command Timeout`. For a slow index build, pass a longer one. `TimeSpan.Zero` means no limit:

```csharp
await runner.SqlFromAsync( "02-Indexes.sql", TimeSpan.FromMinutes( 20 ), cancellationToken );
```

## Write the scripts

Scripts are standard T-SQL. `GO` on a line of its own ends a batch, as it does in `sqlcmd` and SQL Server Management Studio.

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

- **Use `GO` where T-SQL needs a new batch.** `CREATE SCHEMA`, `CREATE VIEW`, `CREATE PROCEDURE`, `CREATE FUNCTION`, and `CREATE TRIGGER` must each start one. So must a statement that uses a column added earlier in the same file.
- **`GO 5` runs the batch five times.**
- **`GO` inside a string, a comment, or a quoted name is left alone.**
- **Variables end with their batch.** A variable declared before a `GO` doesn't exist after it.
- **Other `sqlcmd` commands don't work.** `:r`, `:setvar`, and `$(name)` are sent to the server as they are.

When a batch fails, the log names the file and the line where the batch starts. The line number in SQL Server's own message counts from there.

The scripts run inside a transaction that the provider opens and commits, so leave these out:

- **A `COMMIT` or `ROLLBACK` that ends the migration's transaction.** The migration fails with a `MigrationException`. A `BEGIN TRANSACTION` with its own `COMMIT` is allowed.
- **Statements that SQL Server refuses in a transaction**, such as `CREATE DATABASE`, `ALTER DATABASE`, `BACKUP`, and full-text index changes. Run them from a [code migration](../sqlserver.html#write-a-code-migration), and make them safe to repeat.

## Undo a migration

Override `DownAsync` and run a second script. `AllSqlFromAsync` would run both files, so name them:

```csharp
[Migration( 3000 )]
public class AddUserNotes( SqlServerResourceRunner<AddUserNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "up.sql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "down.sql", cancellationToken );
}
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. It has no shared transaction. If the script has more than one statement, put `BEGIN TRANSACTION;` and `COMMIT;` around them.

## Seed data

Use `INSERT` statements for fixed rows. Use a [code migration](../sqlserver.html#write-a-code-migration) for values that you compute, or that come from configuration. JSON seed documents are only for the document databases.

## Methods

`SqlServerResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it runs |
|--------|--------------|
| `AllSqlFromAsync( cancellationToken )` | Every `.sql` and `.pql` file in the folder. |
| `AllSqlFromAsync( timeout, cancellationToken )` | The same, with a time limit for each batch. |
| `SqlFromAsync( name, cancellationToken )` | One file. |
| `SqlFromAsync( names, cancellationToken )` | Several files, in order. |
| `SqlFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for each batch. |

A name that isn't embedded in the assembly fails with `FileNotFoundException`.

## See also

- [SQL Server reference](reference.html)
- [Squash SQL Server migrations](squash.html)
- [Code migrations](../code-migrations.html)
