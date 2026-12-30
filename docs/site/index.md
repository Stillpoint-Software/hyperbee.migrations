---
layout: default
title: Database migrations for .NET
description: "Versioned, journaled database migrations for .NET. Write each change as a C# class or an embedded script, and run it once per environment on Aerospike, Couchbase, MongoDB, OpenSearch, PostgreSQL, SQL Server, or SQLite."
nav_order: 1
tableOfContents: false
hero:
  title: Database migrations for .NET
  tagline: Versioned, journaled migrations for PostgreSQL, SQL Server, SQLite, MongoDB, Couchbase, Aerospike, and OpenSearch.
  image:
    alt: Hyperbee logo
    light: ../starlight/src/assets/hyperbee-light.svg
    dark: ../starlight/src/assets/hyperbee-dark.svg
  actions:
    - text: Get started
      link: getting-started.html
      icon: right-arrow
    - text: View on GitHub
      link: https://github.com/Stillpoint-Software/hyperbee.migrations
      icon: external
      variant: minimal
---

```bash
dotnet add package Hyperbee.Migrations.Providers.Sqlite
```

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Providers.Sqlite.Resources;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddSqliteConnection( "Data Source=app.db" );
builder.Services.AddSqliteMigrations();

using var host = builder.Build();

await host.Services.GetRequiredService<SqliteMigrationRunner>().RunAsync();

[Migration( 1000 )]
public class CreateUsers( SqliteResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllSqlFromAsync( cancellationToken );
}
```

```sql
-- Resources/1000-CreateUsers/CreateUsers.sql
CREATE TABLE users
(
    user_id INTEGER PRIMARY KEY,
    name    TEXT NOT NULL
);
```

```xml
<!-- MyApp.csproj -->
<ItemGroup>
  <EmbeddedResource Include="Resources\**\*.sql" />
</ItemGroup>
```

The first run creates the `users` table and records version 1000. The next run finds the record and does nothing.

Hyperbee Migrations is a database migration framework for .NET. It gives your team a
structured, version-controlled way to evolve database schemas and data across every
environment, from local dev boxes to production clusters. You describe changes in C# classes
or embedded resource files, which are discovered, ordered, and run automatically.

## Key Features

- Supports **Aerospike**, **Couchbase**, **MongoDB**, **OpenSearch**, **PostgreSQL**, **SQL Server**, and **SQLite**
- Code migrations with full dependency injection
- Resource migrations with embedded SQL, N1QL, AQL, MongoDB commands, and OpenSearch DDL
- Document seeding from JSON files
- Distributed locking to prevent concurrent migrations
- Profile-based environment scoping
- Migrations that run on a cron schedule
- Migration journaling and record tracking
- Standalone runners with Docker support

## A C# migration

A migration can also be plain C#. It is a class with a version attribute:

```csharp
[Migration(1)]
public class CreatePeopleCollection : Migration
{
    public override async Task UpAsync(CancellationToken cancellationToken = default)
    {
        // apply the change
    }

    public override async Task DownAsync(CancellationToken cancellationToken = default)
    {
        // optionally reverse the change
    }
}
```

Migrations are discovered by reflection, executed in version order, and journaled so
they only run once.

## Documentation Guide

| Page | What You Will Find |
|------|--------------------|
| [Concepts](concepts.html) | Core concepts: migration types, versioning, idempotency, profiles, locking |
| [Getting Started](getting-started.html) | Step-by-step setup for each provider |
| [Code Migrations](code-migrations.html) | Writing C# code migrations with dependency injection |
| [Continuous Migrations](continuous-migrations.html) | Long-running, scheduled, and repeating migrations |
| [Resource Migrations](resource-migrations.html) | Declarative migrations with embedded resource files |
| [Runners](runners.html) | Standalone runners, CLI reference, Docker |
| [Multi-Provider Hosts](multi-provider-hosts.html) | Composing two or more providers in a single application |
| [Aerospike](aerospike.html) | Aerospike provider reference |
| [Couchbase](couchbase.html) | Couchbase provider reference |
| [MongoDB](mongodb.html) | MongoDB provider reference |
| [OpenSearch](opensearch.html) | OpenSearch provider reference |
| [OpenSearch FAQ - Template Propagation](opensearch-template-propagation-faq.html) | Detailed FAQ on OpenSearch index-template behavior |
| [PostgreSQL](postgresql.html) | PostgreSQL provider reference |
| [SQL Server](sqlserver.html) | SQL Server and Azure SQL provider reference |
| [SQLite](sqlite.html) | SQLite provider reference |
| [Squashing Migrations](squashing-migrations.html) | Compact long migration histories into a single fast-applying migration |
| [Troubleshooting](troubleshooting.html) | Common errors, recovery flows, frequently asked questions |
| [Supported Versions](supported-versions.html) | .NET TFMs and provider-server versions |
| [Advanced Topics](advanced.html) | Custom providers, retry strategies, locking internals |

## Installation

Install the provider package that matches your database:

```bash
dotnet add package Hyperbee.Migrations.Providers.Aerospike
dotnet add package Hyperbee.Migrations.Providers.Couchbase
dotnet add package Hyperbee.Migrations.Providers.MongoDB
dotnet add package Hyperbee.Migrations.Providers.OpenSearch
dotnet add package Hyperbee.Migrations.Providers.Postgres
dotnet add package Hyperbee.Migrations.Providers.SqlServer
dotnet add package Hyperbee.Migrations.Providers.Sqlite
```

The core library is referenced transitively by every provider package; install it directly only if you are writing a custom record store:

```bash
dotnet add package Hyperbee.Migrations
```

## Credits

The Hyperbee Migrations API is heavily influenced by
[Fluent Migrator](https://github.com/schambers/fluentmigrator),
[Raven Migrations](https://github.com/migrating-ravens/RavenMigrations), and
[DbUp](https://github.com/DbUp/DbUp). Special thanks to:

- [Cronos](https://github.com/HangfireIO/Cronos) -- cron expression support
- [Couchbase .NET Client](https://github.com/couchbase/couchbase-net-client) -- Couchbase connectivity and DI extensions
- [Raven Migrations](https://github.com/migrating-ravens/RavenMigrations) -- migration pattern inspiration

## Contributing

We welcome contributions! See the
[repo-local CONTRIBUTING guide](https://github.com/Stillpoint-Software/hyperbee.migrations/blob/main/CONTRIBUTING.md)
for the development setup, coding conventions, and the provider-author DI
checklist.
