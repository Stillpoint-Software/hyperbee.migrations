---
layout: default
title: Database migrations for .NET
description: "Versioned, journaled database migrations for .NET. Write each change as a C# class or an embedded script, and run it once per environment on Aerospike, Cassandra, Couchbase, DynamoDB, MongoDB, MySQL, OpenSearch, PostgreSQL, CockroachDB, YugabyteDB, SQL Server, or SQLite."
nav_order: 1
tableOfContents: false
hero:
  title: Database migrations for .NET
  tagline: One way to version, script, schedule, and squash changes, for NoSQL and SQL databases.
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

## Why Hyperbee Migrations

<div class="hb-cards">
<div>

### NoSQL is a first-class citizen

Aerospike, Couchbase, DynamoDB, MongoDB, and OpenSearch each have their own script language for indexes, collections, templates, and more. MySQL, PostgreSQL, SQL Server, and SQLite run plain SQL, and Cassandra runs plain CQL.

[See the providers](providers.html)

</div>
<div>

### Migrations as scripts and data

Keep a change in a SQL, SQL++, or statement file, and seed documents from JSON. The files are reviewed like code and compiled into your assembly, so there is nothing extra to deploy.

[Resource migrations](resource-migrations.html)

</div>
<div>

### Squash a long history

Replace years of old migrations with one. The squash tool builds it for you from a temporary database, and environments that already ran the originals just record it.

[Squashing migrations](squashing-migrations.html)

</div>
<div>

### Work that repeats

Run a migration on a cron schedule, or keep one going until its work is done. It uses the same runner, ledger, and lock as every other migration.

[Continuous migrations](continuous-migrations.html)

</div>
</div>

## A complete example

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

## Choose your database

The migration classes are the same everywhere. Each provider has its own guide and reference. To see how they differ, [compare the providers](providers.html).

<div class="hb-cards">
<div>

### Aerospike

Creates secondary indexes with short AQL-style scripts and loads records from JSON files.

[Overview](aerospike.html) · [Resources](aerospike/resource-migrations.html) · [Statements](aerospike/statements.html) · [Squash](aerospike/squash.html) · [Reference](aerospike/reference.html)

</div>
<div>

### Cassandra

Runs plain CQL files on Apache Cassandra and ScyllaDB.

[Overview](cassandra.html) · [Resources](cassandra/resource-migrations.html) · [Squash](cassandra/squash.html) · [Reference](cassandra/reference.html)

</div>
<div>

### Couchbase

Creates buckets, scopes, collections, and indexes with SQL++ scripts, and loads documents from JSON files.

[Overview](couchbase.html) · [Resources](couchbase/resource-migrations.html) · [Statements](couchbase/statements.html) · [Squash](couchbase/squash.html) · [Reference](couchbase/reference.html)

</div>
<div>

### DynamoDB

Creates and changes tables with the JSON of the AWS API, and changes items with PartiQL.

[Overview](dynamodb.html) · [Resources](dynamodb/resource-migrations.html) · [Statements](dynamodb/statements.html) · [Squash](dynamodb/squash.html) · [Reference](dynamodb/reference.html)

</div>
<div>

### MongoDB

Creates collections and indexes from short scripts, and loads documents from JSON files.

[Overview](mongodb.html) · [Resources](mongodb/resource-migrations.html) · [Statements](mongodb/statements.html) · [Squash](mongodb/squash.html) · [Reference](mongodb/reference.html)

</div>
<div>

### MySQL

Runs plain SQL files on MySQL and MariaDB.

[Overview](mysql.html) · [Resources](mysql/resource-migrations.html) · [Squash](mysql/squash.html) · [Reference](mysql/reference.html)

</div>
<div>

### OpenSearch

Manages indices, mappings, templates, aliases, and ISM policies, including on AWS.

[Overview](opensearch.html) · [Resources](opensearch/resource-migrations.html) · [Statements](opensearch/statements.html) · [Squash](opensearch/squash.html) · [Reference](opensearch/reference.html)

</div>
<div>

### PostgreSQL

Runs plain SQL files. If a script fails, the database is rolled back to where it was. Also runs on [CockroachDB and YugabyteDB](postgresql.html#cockroachdb-and-yugabytedb).

[Overview](postgresql.html) · [Resources](postgresql/resource-migrations.html) · [Squash](postgresql/squash.html) · [Reference](postgresql/reference.html)

</div>
<div>

### SQL Server

Runs plain T-SQL files with `GO` batches, on SQL Server and Azure SQL. If a script fails, the database is rolled back to where it was.

[Overview](sqlserver.html) · [Resources](sqlserver/resource-migrations.html) · [Squash](sqlserver/squash.html) · [Reference](sqlserver/reference.html)

</div>
<div>

### SQLite

Runs plain SQL files on a database file. No server or container is needed.

[Overview](sqlite.html) · [Resources](sqlite/resource-migrations.html) · [Squash](sqlite/squash.html) · [Reference](sqlite/reference.html)

</div>
</div>

## Also included

- **Dependency injection:** a migration can use your own services, database clients, and loggers.
- **A lock in the database:** when several instances start together, only one runs the migrations.
- **Profiles:** run a migration only in the environments that you choose.
- **Standalone runners:** migrate from a pipeline or a container instead of at startup.
- **Several databases in one application:** each provider has its own runner, ledger, and lock.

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

| Section | What You Will Find |
|---------|--------------------|
| **Start here** | [Overview](overview.html), [Getting Started](getting-started.html), and [Concepts](concepts.html) |
| **Writing migrations** | [Code](code-migrations.html), [resource](resource-migrations.html), and [continuous](continuous-migrations.html) migrations |
| **Running migrations** | [In your application or as a separate step](runners.html), [standalone runners](standalone-runners.html), [several providers in one application](multi-provider-hosts.html), and [locking](locking.html) |
| **Providers** | [A comparison](providers.html), with a guide, squash steps, and reference for each provider |
| **Maintaining migrations** | [Squashing a long history](squashing-migrations.html), and [troubleshooting](troubleshooting.html) |
| **Reference** | The [migration attribute](migration-attribute.html), [options](migration-options.html), [exceptions](exceptions.html), and [supported versions](supported-versions.html) |

## Installation

Install the provider package that matches your database:

```bash
dotnet add package Hyperbee.Migrations.Providers.Aerospike
dotnet add package Hyperbee.Migrations.Providers.Couchbase
dotnet add package Hyperbee.Migrations.Providers.Cassandra
dotnet add package Hyperbee.Migrations.Providers.DynamoDB
dotnet add package Hyperbee.Migrations.Providers.MongoDB
dotnet add package Hyperbee.Migrations.Providers.MySql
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
