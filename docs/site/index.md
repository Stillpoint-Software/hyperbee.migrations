---
layout: default
title: Database migrations for .NET
description: "Versioned, journaled database migrations for .NET. Write each change as a C# class or an embedded script, and run it once per environment on Aerospike, Couchbase, MongoDB, OpenSearch, PostgreSQL, or SQLite."
nav_order: 1
tableOfContents: false
hero:
  title: Database migrations for .NET
  tagline: Versioned, journaled migrations for PostgreSQL, SQLite, MongoDB, Couchbase, Aerospike, and OpenSearch.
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

## Choose your database

The migration classes are the same everywhere. Each provider has its own guide and reference. To see how they differ, [compare the providers](providers.html).

<div class="hb-cards">
<div>

### Aerospike

Creates secondary indexes with short AQL-style scripts and loads records from JSON files.

[Overview](aerospike.html) · [Resources](aerospike/resource-migrations.html) · [Statements](aerospike/statements.html) · [Squash](aerospike/squash.html) · [Reference](aerospike/reference.html)

</div>
<div>

### Couchbase

Creates buckets, scopes, collections, and indexes with SQL++ scripts, and loads documents from JSON files.

[Overview](couchbase.html) · [Resources](couchbase/resource-migrations.html) · [Statements](couchbase/statements.html) · [Squash](couchbase/squash.html) · [Reference](couchbase/reference.html)

</div>
<div>

### MongoDB

Creates collections and indexes from short scripts, and loads documents from JSON files.

[Overview](mongodb.html) · [Resources](mongodb/resource-migrations.html) · [Statements](mongodb/statements.html) · [Squash](mongodb/squash.html) · [Reference](mongodb/reference.html)

</div>
<div>

### OpenSearch

Manages indices, mappings, templates, aliases, and ISM policies, including on AWS.

[Overview](opensearch.html) · [Resources](opensearch/resource-migrations.html) · [Statements](opensearch/statements.html) · [Squash](opensearch/squash.html) · [Reference](opensearch/reference.html)

</div>
<div>

### PostgreSQL

Runs plain SQL files. If a script fails, the database is rolled back to where it was.

[Overview](postgresql.html) · [Resources](postgresql/resource-migrations.html) · [Squash](postgresql/squash.html) · [Reference](postgresql/reference.html)

</div>
<div>

### SQLite

Runs plain SQL files on a database file. No server or container is needed.

[Overview](sqlite.html) · [Resources](sqlite/resource-migrations.html) · [Squash](sqlite/squash.html) · [Reference](sqlite/reference.html)

</div>
</div>

## Key Features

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
| [Getting Started](getting-started.html) | How to register each provider and run a first migration |
| [Code Migrations](code-migrations.html) | Writing C# code migrations with dependency injection |
| [Continuous Migrations](continuous-migrations.html) | Long-running, scheduled, and repeating migrations |
| [Resource Migrations](resource-migrations.html) | Declarative migrations with embedded resource files |
| [Runners](runners.html) | Standalone runners, CLI reference, Docker |
| [Multi-Provider Hosts](multi-provider-hosts.html) | Composing two or more providers in a single application |
| [Providers](providers.html) | A comparison of the providers, with links to the guide, squash steps, and reference for each |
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
