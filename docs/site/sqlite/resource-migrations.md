---
layout: default
title: SQLite resource migrations
nav_label: Resource migrations
description: "Run embedded SQLite scripts as migrations: folders, project file, script format, and undo scripts."
parent: SQLite Provider
nav_order: 1
---

# SQLite resource migrations

A resource migration runs `.sql` files that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the SQLite details.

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
using Hyperbee.Migrations.Providers.Sqlite.Resources;

[Migration( 1000 )]
public class CreateUsers( SqliteResourceRunner<CreateUsers> runner ) : Migration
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

## Write the scripts

Scripts are standard SQLite SQL. A file can hold several statements, separated by semicolons.

```sql
CREATE TABLE users
(
    user_id INTEGER PRIMARY KEY,
    name    TEXT NOT NULL,
    email   TEXT NOT NULL
);

CREATE UNIQUE INDEX idx_users_email ON users (email);
```

The scripts run inside a transaction that the provider opens and commits, so leave these out:

- **`BEGIN` and `COMMIT`.** The transaction is already open, and SQLite doesn't nest them.
- **`VACUUM`.** SQLite refuses it in a transaction. Run it outside your migrations.
- **`PRAGMA foreign_keys`.** SQLite ignores it in a transaction, without an error. Set it in the connection string.

### Rebuild a table that others reference

> **This can delete data.** `Microsoft.Data.Sqlite` turns foreign keys **on**. If you drop a table, SQLite deletes its rows first, and with them the rows of any table that references it with `ON DELETE CASCADE`.

SQLite's `ALTER TABLE` is limited, so many changes need a new table: create it, copy the rows, drop the old table, and rename the new one. Turn foreign keys off for the connection that runs the migration:

```csharp
services.AddSqliteConnection( "Data Source=app.db;Foreign Keys=False" );
```

In a test, run `PRAGMA foreign_key_check;` afterwards. It lists rows whose parent is missing.

## Undo a migration

Override `DownAsync` and run a second script. `AllSqlFromAsync` would run both files, so name them:

```csharp
[Migration( 3000 )]
public class AddUserNotes( SqliteResourceRunner<AddUserNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "up.sql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "down.sql", cancellationToken );
}
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. It has no shared transaction. If the script has more than one statement, put `BEGIN;` and `COMMIT;` around them.

## Seed data

Use `INSERT` statements for fixed rows. Use a [code migration](../sqlite.html#write-a-code-migration) for values that you compute, or that come from configuration. JSON seed documents are only for the document databases.

## Methods

`SqliteResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it runs |
|--------|--------------|
| `AllSqlFromAsync( cancellationToken )` | Every `.sql` and `.pql` file in the folder. |
| `AllSqlFromAsync( timeout, cancellationToken )` | The same, with a time limit for each file. |
| `SqlFromAsync( name, cancellationToken )` | One file. |
| `SqlFromAsync( names, cancellationToken )` | Several files, in order. |
| `SqlFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for each file. |

A name that isn't embedded in the assembly fails with `FileNotFoundException`.

## See also

- [SQLite reference](reference.html)
- [Squash SQLite migrations](squash.html)
- [Code migrations](../code-migrations.html)
