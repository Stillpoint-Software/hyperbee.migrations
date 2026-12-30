# Hyperbee.Migrations.Providers.MySql

The MySQL and MariaDB provider for [Hyperbee.Migrations](https://github.com/Stillpoint-Software/hyperbee.migrations) -- a versioned, journaled migration framework for .NET. Built on `MySqlConnector`.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.MySql
```

## Quick start

```csharp
using Hyperbee.Migrations.Providers.MySql;
using MySqlConnector;

var builder = WebApplication.CreateBuilder( args );
var connectionString = builder.Configuration.GetConnectionString( "Migrations" );

builder.Services.AddSingleton( _ => new MySqlDataSource( connectionString ) );
builder.Services.AddMySqlMigrations();

var app = builder.Build();

await app.Services
    .GetRequiredService<MySqlMigrationRunner>()
    .RunAsync( app.Lifetime.ApplicationStopping );

app.Run();
```

A migration uses raw `.sql` files via `MySqlResourceRunner`:

```csharp
[Migration( 1000 )]
public class CreateUsers( MySqlResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}
```

The runner executes every `.sql` file in the folder `Resources/1000-CreateUsers/`. Mark each one `<EmbeddedResource>`, and name the folder once per assembly:

```csharp
[assembly: ResourceLocation( "Acme.App.Migrations.Resources" )]
```

## Before you write migrations

- **A failed migration is not rolled back.** MySQL and MariaDB commit each DDL statement by itself. The next run stops with `MigrationInterruptedException` until you have repaired the database, so keep each migration small.
- **Leave `DELIMITER` out of scripts.** It belongs to the `mysql` command-line client. Stored procedures work without it.
- **To collapse old migrations into one**, also reference `Hyperbee.Migrations.Providers.MySql.Squash` and run `hyperbee-migrations squash --provider mysql`.

## Documentation

For configuration reference, resource layout and operational guidance, see:

**https://stillpoint-software.github.io/hyperbee.migrations/mysql.html**
