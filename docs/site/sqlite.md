---
layout: default
title: SQLite Provider
nav_label: SQLite
description: "Run versioned SQLite migrations from .NET: install the package, register a connection, and write your first SQL and C# migrations."
section: Providers
nav_order: 6
---

# SQLite Provider

The SQLite provider runs plain `.sql` files, or C# code that uses `Microsoft.Data.Sqlite`. A migration and its ledger record share one transaction, so a failed migration leaves nothing behind.

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.Sqlite
```

There is no server to install. The package brings `Microsoft.Data.Sqlite` with it, which includes SQLite.

## Register

Register a connection, then the migrations:

```csharp
// Program.cs
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddSqliteConnection( "Data Source=app.db" );

builder.Services.AddSqliteMigrations();

using var host = builder.Build();

await host.Services.GetRequiredService<SqliteMigrationRunner>().RunAsync();
```

- A console application also needs the package `Microsoft.Extensions.Hosting`. A web application already has it.
- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `SqliteMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).
- The database must be a file. For a database in memory, see [Connection strings](sqlite/reference.html#connection-strings).

## Write a resource migration

A resource migration runs files that are embedded in your assembly. Put them in a folder named `Resources/{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    CreateUsers.sql
```

`Resources/1000-CreateUsers/CreateUsers.sql`:

```sql
CREATE TABLE users
(
    user_id INTEGER PRIMARY KEY,
    name    TEXT NOT NULL,
    email   TEXT NOT NULL UNIQUE
);
```

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Sqlite.Resources;

[Migration( 1000 )]
public class CreateUsers( SqliteResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}
```

Embed the files in the project file:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\**\*.sql" />
</ItemGroup>
```

The `ResourceLocation` attribute in the registration example names the folder: the project's root namespace, plus `Resources`.

## Write a code migration

Inject `SqliteConnectionFactory`, or any other registered service, when the work needs parameters or logic:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Sqlite;

[Migration( 2000 )]
public class SeedAdmin( SqliteConnectionFactory connections ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );
        await using var command = connection.CreateCommand();

        command.CommandText =
            """
            INSERT INTO users (name, email)
            VALUES (@name, @email)
            ON CONFLICT DO NOTHING
            """;
        command.Parameters.AddWithValue( "@name", "Admin" );
        command.Parameters.AddWithValue( "@email", "admin@example.com" );

        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

Two rules apply to a connection that you open yourself:

- **Make the work safe to repeat**, as `ON CONFLICT DO NOTHING` does here. Your connection commits separately from the ledger record.
- **Don't use it after a resource script in the same migration.** The script holds SQLite's only write lock until the migration ends, so your write fails with `database is locked`. Use two migrations.

## Run it

Start the application. The first run creates the file and the table, adds the row, and records both versions. The next run finds the records and does nothing.

To see what has run:

```sql
SELECT record_id, run_on FROM migration_ledger ORDER BY run_on;
```

To run migrations as a separate deployment step, use the [standalone runner](sqlite/reference.html#standalone-runner).

## Next steps

- [SQLite resource migrations](sqlite/resource-migrations.html): folders, scripts, and undo scripts.
- [Squash SQLite migrations](sqlite/squash.html): replace a long history with one migration.
- [SQLite reference](sqlite/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
