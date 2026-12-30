---
layout: default
title: PostgreSQL Provider
nav_label: PostgreSQL
description: "Run versioned PostgreSQL migrations from .NET: install the package, register Npgsql, and write your first SQL and C# migrations."
section: Providers
nav_order: 5
---

# PostgreSQL Provider

The PostgreSQL provider runs plain `.sql` files, or C# code that uses Npgsql. A migration and its ledger record share one transaction, so a failed migration leaves nothing behind.

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.Postgres
```

It works with PostgreSQL 14 and later. The package brings Npgsql with it.

## Register

Register an `NpgsqlDataSource`, then the migrations:

```csharp
// Program.cs
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddNpgsqlDataSource( "Host=localhost;Database=app;Username=postgres;Password=secret" );

builder.Services.AddPostgresMigrations();

using var host = builder.Build();

await host.Services.GetRequiredService<PostgresMigrationRunner>().RunAsync();
```

- A console application also needs the package `Microsoft.Extensions.Hosting`. A web application already has it.
- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `PostgresMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).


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
    user_id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
    name    text NOT NULL,
    email   text NOT NULL UNIQUE
);
```

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Postgres.Resources;

[Migration( 1000 )]
public class CreateUsers( PostgresResourceRunner<CreateUsers> runner ) : Migration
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

Inject `NpgsqlDataSource`, or any other registered service, when the work needs parameters or logic:

```csharp
using Hyperbee.Migrations;
using Npgsql;

[Migration( 2000 )]
public class SeedAdmin( NpgsqlDataSource dataSource ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var command = dataSource.CreateCommand(
            """
            INSERT INTO users (name, email)
            VALUES (@name, @email)
            ON CONFLICT DO NOTHING
            """ );

        command.Parameters.AddWithValue( "name", "Admin" );
        command.Parameters.AddWithValue( "email", "admin@example.com" );

        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

Your own connection commits separately from the ledger record, so make the work safe to repeat, as `ON CONFLICT DO NOTHING` does here.

## Run it

Start the application. The first run creates the table, adds the row, and records both versions. The next run finds the records and does nothing.

To see what has run:

```sql
SELECT record_id, run_on FROM migration.ledger ORDER BY run_on;
```

To run migrations as a separate deployment step, use the [standalone runner](postgresql/reference.html#standalone-runner).

## Next steps

- [PostgreSQL resource migrations](postgresql/resource-migrations.html): folders, scripts, and undo scripts.
- [Squash PostgreSQL migrations](postgresql/squash.html): replace a long history with one migration.
- [PostgreSQL reference](postgresql/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
