---
layout: default
title: MySQL Provider
nav_label: MySQL
description: "Run versioned MySQL and MariaDB migrations from .NET: install the package, register a data source, and write your first SQL and C# migrations."
section: Providers
nav_order: 3
---

# MySQL Provider

The MySQL provider runs plain `.sql` files, or C# code that uses `MySqlConnector`, on MySQL and MariaDB. **A failed migration is not rolled back**, because both databases commit each schema change by itself. The runner stops the next run instead. See [When a migration fails](mysql/reference.html#when-a-migration-fails).

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.MySql
```

It works with MySQL 8.0 and later, and MariaDB 10.6 and later. The package brings `MySqlConnector` with it.

## Register

Register a `MySqlDataSource`, then the migrations:

```csharp
// Program.cs
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MySql;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MySqlConnector;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddSingleton( _ => new MySqlDataSource( "Server=localhost;Database=app;User ID=root;Password=secret" ) );

builder.Services.AddMySqlMigrations();

using var host = builder.Build();

await host.Services.GetRequiredService<MySqlMigrationRunner>().RunAsync();
```

- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `MySqlMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).
- The connection string must name a database that exists. The provider creates its tables in it.
- For passwords that expire, such as cloud access tokens, build the data source with `MySqlDataSourceBuilder` and call `UsePeriodicPasswordProvider`.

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
    user_id int AUTO_INCREMENT PRIMARY KEY,
    name    varchar(200) NOT NULL,
    email   varchar(320) NOT NULL UNIQUE
);
```

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MySql.Resources;

[Migration( 1000 )]
public class CreateUsers( MySqlResourceRunner<CreateUsers> runner ) : Migration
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

Inject `MySqlDataSource`, or any other registered service, when the work needs parameters or logic:

```csharp
using Hyperbee.Migrations;
using MySqlConnector;

[Migration( 2000 )]
[DataMigration]
public class SeedAdmin( MySqlDataSource dataSource ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );
        await using var command = connection.CreateCommand();

        command.CommandText =
            """
            INSERT INTO users (name, email)
            SELECT @name, @email FROM DUAL
            WHERE NOT EXISTS (SELECT 1 FROM users WHERE email = @email)
            """;
        command.Parameters.AddWithValue( "@name", "Admin" );
        command.Parameters.AddWithValue( "@email", "admin@example.com" );

        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

Make the work safe to repeat, as `WHERE NOT EXISTS` does here. Your connection commits separately from the ledger record.

### Change a large table in batches

A migration may change a large table in small batches, each in a transaction of its own, for as long as it needs. [Continuous migrations](continuous-migrations.html#icontinuousmigration-interface) shows how to repeat a batch until the work is done.

- **No other runner starts in that time.** The lock is renewed until the migrations finish.
- **To continue a migration that was stopped, set `ForceResume = true` for one run.** Finished batches stay, so write the migration to skip them.
- **A canceled run doesn't throw.** `RunAsync` logs an error and returns, so check the ledger if your deployment depends on the result.

## Run it

Start the application. The first run creates the table, adds the row, and records both versions. The next run finds the records and does nothing.

To see what has run:

```sql
SELECT record_id, run_on FROM migration_ledger ORDER BY run_on;
```

To run migrations as a separate deployment step, use the [standalone runner](mysql/reference.html#standalone-runner).

## Next steps

- [MySQL resource migrations](mysql/resource-migrations.html): folders, scripts, and undo scripts.
- [Squash MySQL migrations](mysql/squash.html): replace a long history with one migration.
- [MySQL reference](mysql/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
