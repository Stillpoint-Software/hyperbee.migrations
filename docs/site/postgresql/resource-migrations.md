---
layout: default
title: PostgreSQL resource migrations
nav_label: Resource migrations
description: "Run embedded PostgreSQL scripts as migrations: folders, project file, script format, and undo scripts."
parent: PostgreSQL Provider
nav_order: 1
---

# PostgreSQL resource migrations

A resource migration runs `.sql` files that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the PostgreSQL details.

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
using Hyperbee.Migrations.Providers.Postgres.Resources;

[Migration( 1000 )]
public class CreateUsers( PostgresResourceRunner<CreateUsers> runner ) : Migration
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

Scripts are standard PostgreSQL SQL. A file can hold several statements, separated by semicolons. The provider sends the whole file to the server as one command.

```sql
CREATE TABLE users
(
    user_id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name    text NOT NULL,
    email   text NOT NULL
);

CREATE UNIQUE INDEX idx_users_email ON users (email);
```

The scripts run inside a transaction that the provider opens and commits, so leave these out:

- **`BEGIN` and `COMMIT`.** A `COMMIT` would end the transaction early.
- **`CREATE INDEX CONCURRENTLY` and `VACUUM`.** They can't run in a transaction. Run them from a [code migration](../postgresql.html#write-a-code-migration), and make them safe to repeat.

## Undo a migration

Override `DownAsync` and run a second script. `AllSqlFromAsync` would run both files, so name them:

```csharp
[Migration( 3000 )]
public class AddUserNotes( PostgresResourceRunner<AddUserNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "up.sql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "down.sql", cancellationToken );
}
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. It has no shared transaction. PostgreSQL still runs one file as one transaction, unless the file has its own `COMMIT`.

## Seed data

Use `INSERT` statements for fixed rows. Use a [code migration](../postgresql.html#write-a-code-migration) for values that you compute, or that come from configuration. JSON seed documents are only for the document databases.

## Methods

`PostgresResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it runs |
|--------|--------------|
| `AllSqlFromAsync( cancellationToken )` | Every `.sql` and `.pql` file in the folder. |
| `AllSqlFromAsync( timeout, cancellationToken )` | The same, with a time limit for each file. |
| `SqlFromAsync( name, cancellationToken )` | One file. |
| `SqlFromAsync( names, cancellationToken )` | Several files, in order. |
| `SqlFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for each file. |

A name that isn't embedded in the assembly fails with `FileNotFoundException`.

## See also

- [PostgreSQL reference](reference.html)
- [Squash PostgreSQL migrations](squash.html)
- [Code migrations](../code-migrations.html)
