---
layout: default
title: SQL Server Provider
nav_label: SQL Server
description: "Run versioned SQL Server and Azure SQL migrations from .NET: install the package, register a connection, and write your first T-SQL and C# migrations."
section: Providers
nav_order: 5
---

# SQL Server Provider

The SQL Server provider runs plain `.sql` files with `GO` batches, or C# code that uses `Microsoft.Data.SqlClient`. It is for SQL Server and Azure SQL. A migration and its ledger record share one transaction, so a failed migration leaves nothing behind.

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.SqlServer
```

It needs SQL Server 2016 or later. The package brings `Microsoft.Data.SqlClient` with it.

## Register

Register a connection, then the migrations:

```csharp
// Program.cs
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.SqlServer;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddSqlServerConnection( "Server=localhost;Database=app;User ID=sa;Password=secret;TrustServerCertificate=true" );

builder.Services.AddSqlServerMigrations();

using var host = builder.Build();

await host.Services.GetRequiredService<SqlServerMigrationRunner>().RunAsync();
```

- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `SqlServerMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).
- The database must exist. The provider creates its own schema and tables in it, but not the database.
- For access tokens, see [Configure each connection](sqlserver/reference.html#configure-each-connection).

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
    user_id int IDENTITY PRIMARY KEY,
    name    nvarchar(200) NOT NULL,
    email   nvarchar(320) NOT NULL UNIQUE
);
GO

CREATE VIEW user_names AS
    SELECT name FROM users;
```

`GO` ends a batch, as it does in `sqlcmd`.

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.SqlServer.Resources;

[Migration( 1000 )]
public class CreateUsers( SqlServerResourceRunner<CreateUsers> runner ) : Migration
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

Inject `SqlServerConnectionFactory`, or any other registered service, when the work needs parameters or logic:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.SqlServer;

[Migration( 2000 )]
[DataMigration]
public class SeedAdmin( SqlServerConnectionFactory connections ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );
        await using var command = connection.CreateCommand();

        command.CommandText =
            """
            INSERT INTO users (name, email)
            SELECT @name, @email
            WHERE NOT EXISTS (SELECT 1 FROM users WHERE email = @email)
            """;
        command.Parameters.AddWithValue( "@name", "Admin" );
        command.Parameters.AddWithValue( "@email", "admin@example.com" );

        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}
```

Two rules apply to a connection that you open yourself:

- **Make the work safe to repeat**, as `WHERE NOT EXISTS` does here. Your connection commits separately from the ledger record.
- **Don't use it after a resource script in the same migration.** The script keeps its locks until the migration ends, so your command can wait for them until it times out. Use two migrations.

## Run it

Start the application. The first run creates the table and the view, adds the row, and records both versions. The next run finds the records and does nothing.

To see what has run:

```sql
SELECT record_id, run_on FROM migration.ledger ORDER BY run_on;
```

To run migrations as a separate deployment step, use the [standalone runner](sqlserver/reference.html#standalone-runner).

## Next steps

- [SQL Server resource migrations](sqlserver/resource-migrations.html): folders, scripts, and undo scripts.
- [Squash SQL Server migrations](sqlserver/squash.html): replace a long history with one migration.
- [SQL Server reference](sqlserver/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
