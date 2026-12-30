# Hyperbee.Migrations.Providers.SqlServer

The SQL Server and Azure SQL provider for [Hyperbee.Migrations](https://github.com/Stillpoint-Software/hyperbee.migrations) -- a versioned, journaled migration framework for .NET. Built on `Microsoft.Data.SqlClient`.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.SqlServer
```

## Quick start

```csharp
using Hyperbee.Migrations.Providers.SqlServer;

var builder = WebApplication.CreateBuilder( args );

builder.Services.AddSqlServerConnection( builder.Configuration.GetConnectionString( "Migrations" ) );
builder.Services.AddSqlServerMigrations();

var app = builder.Build();

await app.Services
    .GetRequiredService<SqlServerMigrationRunner>()
    .RunAsync( app.Lifetime.ApplicationStopping );

app.Run();
```

A migration uses raw `.sql` files via `SqlServerResourceRunner`:

```csharp
[Migration( 1000 )]
public class CreateUsers( SqlServerResourceRunner<CreateUsers> runner ) : Migration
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

- **`GO` separates batches**, as it does in `sqlcmd`. `CREATE SCHEMA`, `CREATE VIEW` and `CREATE PROCEDURE` need a batch of their own.
- **Scripts run in one transaction with the ledger row.** A failed migration rolls back completely.
- **A connection you open yourself commits separately.** Make that work safe to repeat, and do not mix it with scripts in one migration.
- **To collapse old migrations into one**, also reference `Hyperbee.Migrations.Providers.SqlServer.Squash` and run `hyperbee-migrations squash --provider sqlserver`.

## Documentation

For configuration reference, resource layout and operational guidance, see:

**https://stillpoint-software.github.io/hyperbee.migrations/sqlserver.html**
