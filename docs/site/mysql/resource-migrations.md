---
layout: default
title: MySQL resource migrations
nav_label: Resource migrations
description: "Run embedded MySQL scripts as migrations: folders, project file, script format, and undo scripts."
parent: MySQL Provider
nav_order: 1
---

# MySQL resource migrations

A resource migration runs `.sql` files that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the MySQL details.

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
using Hyperbee.Migrations.Providers.MySql.Resources;

[Migration( 1000 )]
public class CreateUsers( MySqlResourceRunner<CreateUsers> runner ) : Migration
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

All files of one call share a connection. Each file has the connection's command timeout, which is 30 seconds unless the connection string sets `Default Command Timeout`. For a slow index build, pass a longer one. `TimeSpan.Zero` means no limit:

```csharp
await runner.SqlFromAsync( "02-Indexes.sql", TimeSpan.FromMinutes( 20 ), cancellationToken );
```

## Write the scripts

Scripts are standard SQL, with statements separated by semicolons. The provider sends the whole file to the server as one command, and the server finds where each statement ends.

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
- **Other client commands don't work either**, such as `SOURCE`.
- **User variables need a connection string setting.** For a script that uses `@name`, add `Allow User Variables=true`.
- **A file must fit in the server's `max_allowed_packet`.** Split up very large data files.

A script stops at its first error, and what ran before it stays. These habits make that easy to repair:

- **Change one thing per migration.** Then a failure leaves little to repair.
- **Use one `ALTER TABLE` for several changes to a table.** The statement makes all of its changes or none.
- **Put data changes in a transaction.** A script of only `INSERT`, `UPDATE`, and `DELETE` statements can use `START TRANSACTION;` and `COMMIT;`.

## Undo a migration

Override `DownAsync` and run a second script. `AllSqlFromAsync` would run both files, so name them:

```csharp
[Migration( 3000 )]
public class AddUserNotes( MySqlResourceRunner<AddUserNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "up.sql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "down.sql", cancellationToken );
}
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. MySQL commits each schema change by itself, so if the script fails, the statements before the error stay.

## Seed data

Use `INSERT` statements for fixed rows. Use a [code migration](../mysql.html#write-a-code-migration) for values that you compute, or that come from configuration. JSON seed documents are only for the document databases.

## Methods

`MySqlResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it runs |
|--------|--------------|
| `AllSqlFromAsync( cancellationToken )` | Every `.sql` and `.pql` file in the folder. |
| `AllSqlFromAsync( timeout, cancellationToken )` | The same, with a time limit for each file. |
| `SqlFromAsync( name, cancellationToken )` | One file. |
| `SqlFromAsync( names, cancellationToken )` | Several files, in order. |
| `SqlFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for each file. |

A name that isn't embedded in the assembly fails with `FileNotFoundException`.

## See also

- [MySQL reference](reference.html)
- [Squash MySQL migrations](squash.html)
- [Code migrations](../code-migrations.html)
