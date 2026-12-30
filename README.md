# Hyperbee.Migrations

[![Tests](https://github.com/Stillpoint-Software/hyperbee.migrations/actions/workflows/run_tests.yml/badge.svg)](https://github.com/Stillpoint-Software/hyperbee.migrations/actions/workflows/run_tests.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)
[![NuGet](https://img.shields.io/nuget/v/Hyperbee.Migrations.svg)](https://www.nuget.org/packages/Hyperbee.Migrations/)

`Hyperbee.Migrations` runs versioned database migrations for .NET applications. You write each change as a C# class or an embedded
script, and the runner applies it once per environment, in order. It supports Aerospike, Couchbase, MongoDB, OpenSearch, PostgreSQL,
SQL Server, and SQLite.

```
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

Targets `net11.0`, `net10.0`, and `netstandard2.1`. The Aerospike, Couchbase, Postgres, and SQL Server packages have a `net8.0` build
instead of `netstandard2.1`. MIT licensed. [Read the documentation](https://stillpoint-software.github.io/hyperbee.migrations/).

## When to use it

**Use Hyperbee.Migrations when:**

- You use a database that most .NET migration tools don't cover: Aerospike, Couchbase, MongoDB, or OpenSearch.
- One application owns several databases and you want one way to migrate all of them.
- You want migrations with constructor injection, so a migration can use your own services.
- Several instances start at the same time and only one may run the migrations.

**Use something else when:**

- **You use EF Core and want migrations generated from your model.** Use [EF Core migrations](https://learn.microsoft.com/ef/core/managing-schemas/migrations/). Hyperbee.Migrations does not generate schema changes.
- **You use MySQL or Oracle.** There is no provider for them. [FluentMigrator](https://github.com/fluentmigrator/fluentmigrator) and [DbUp](https://github.com/DbUp/DbUp) cover more relational databases.

## Supported providers

| Provider       | Package                                    | Statement format | Locking                         |
| -------------- | ------------------------------------------ | ---------------- | ------------------------------- |
| **Aerospike**  | `Hyperbee.Migrations.Providers.Aerospike`  | AQL-like         | CREATE_ONLY record + TTL        |
| **Couchbase**  | `Hyperbee.Migrations.Providers.Couchbase`  | N1QL             | Couchbase.Extensions.Locks      |
| **MongoDB**    | `Hyperbee.Migrations.Providers.MongoDB`    | shell-like       | document conditional write      |
| **OpenSearch** | `Hyperbee.Migrations.Providers.OpenSearch` | OpenSearch DSL   | `op_type=create` + realtime GET |
| **PostgreSQL** | `Hyperbee.Migrations.Providers.Postgres`   | raw `.sql` files | lock table with expiry          |
| **SQL Server** | `Hyperbee.Migrations.Providers.SqlServer`  | raw `.sql` files | lock table with expiry          |
| **SQLite**     | `Hyperbee.Migrations.Providers.Sqlite`     | raw `.sql` files | lock table with expiry          |

Targets **.NET 11 and 10**, plus **netstandard2.1** for .NET 8 and 9 applications. The Aerospike, Couchbase, Postgres and SQL Server providers ship a **net8.0** build instead of netstandard2.1, because their database clients publish no usable netstandard build. Each package has its own version on NuGet.

The core `Hyperbee.Migrations` package comes with every provider. Install it directly only to write your own provider.

To set up a provider, see [Getting started](https://stillpoint-software.github.io/hyperbee.migrations/getting-started.html) and the page for your database:
[Aerospike](https://stillpoint-software.github.io/hyperbee.migrations/aerospike.html), [Couchbase](https://stillpoint-software.github.io/hyperbee.migrations/couchbase.html), [MongoDB](https://stillpoint-software.github.io/hyperbee.migrations/mongodb.html), [OpenSearch](https://stillpoint-software.github.io/hyperbee.migrations/opensearch.html),
[PostgreSQL](https://stillpoint-software.github.io/hyperbee.migrations/postgresql.html), [SQL Server](https://stillpoint-software.github.io/hyperbee.migrations/sqlserver.html), or [SQLite](https://stillpoint-software.github.io/hyperbee.migrations/sqlite.html). For how migrations work, see [Concepts](https://stillpoint-software.github.io/hyperbee.migrations/concepts.html).

## Squash old migrations

A squash collapses a range of old migrations into one. Environments that already ran the range record the squash without running it. New
environments run only the squash. Each provider except SQL Server has a `.Squash` package, such as `Hyperbee.Migrations.Providers.Postgres.Squash`, and the
`hyperbee-migrations` CLI in [`runners/`](runners/Hyperbee.Migrations.Cli/) generates the script. The CLI is built from this repository. It is not a NuGet
tool.

See [Squashing migrations](https://stillpoint-software.github.io/hyperbee.migrations/squashing-migrations.html). If you still use v2, start with the [v2 to v3 upgrade guide](docs/guides/upgrading-from-v2.md).

## Multi-provider hosts

A single application can register migrations for more than one provider:

```csharp
builder.Services
    .AddPostgresMigrations( opts => { /* ... */ } )
    .AddMongoDBMigrations(  opts => { /* ... */ } );

// Resolve typed runners; the base MigrationRunner resolution throws in
// multi-provider hosts to prevent silent shadowing.
var pg = sp.GetRequiredService<PostgresMigrationRunner>();
var mg = sp.GetRequiredService<MongoDBMigrationRunner>();
```

See [Multi-Provider Hosts](https://stillpoint-software.github.io/hyperbee.migrations/multi-provider-hosts.html) for the full pattern, failure-isolation samples, and the expand/contract recipe for cross-store changes.

## Project layout

| Path                                                   | Contents                                                                    |
| ------------------------------------------------------ | --------------------------------------------------------------------------- |
| [`src/Hyperbee.Migrations/`](src/Hyperbee.Migrations/) | Core: runner, options, record-store contract, conventions, resource helpers |
| [`src/Hyperbee.Migrations.Providers.*/`](src/)         | Per-provider implementations                                                |
| [`runners/Hyperbee.MigrationRunner.*/`](runners/)      | Per-provider standalone runner executables (Docker-ready)                   |
| [`runners/samples/`](runners/samples/)                 | Working samples per provider                                                |
| [`docs/site/`](docs/site/)                             | Documentation content. The Starlight project is in [`docs/starlight/`](docs/starlight/) |
| [`docs/decisions/`](docs/decisions/)                   | Architecture Decision Records                                               |
| [`tests/`](tests/)                                     | Unit + Testcontainers integration tests                                     |

## Documentation

|                            |                                                            |
| -------------------------- | ---------------------------------------------------------- |
| **Concepts & guides**      | https://stillpoint-software.github.io/hyperbee.migrations/ |
| **Operator guides**        | [`docs/guides/`](docs/guides/)                             |
| **Changelog**              | [`CHANGELOG.md`](CHANGELOG.md)                             |

## Building from source

Requires the .NET 11 SDK (the solution builds net11.0, net10.0, netstandard2.1 and net8.0). The .NET 8 runtime is needed only for the `-p:TestOnNet8=true` test run, which exercises the netstandard2.1 and net8.0 builds.

```bash
git clone https://github.com/Stillpoint-Software/hyperbee.migrations.git
cd hyperbee.migrations
dotnet build Hyperbee.Migrations.slnx -c Release
dotnet test  Hyperbee.Migrations.slnx -c Release
```

Integration tests use [Testcontainers](https://dotnet.testcontainers.org/) and require a Docker engine. They are gated behind `#if INTEGRATIONS`; enable with `-p:EnableIntegrationTests=true`.

## Acknowledgments

The framework API draws on prior art in the .NET migration space:

- [Fluent Migrator](https://github.com/schambers/fluentmigrator)
- [Raven Migrations](https://github.com/migrating-ravens/RavenMigrations)
- [DbUp](https://github.com/DbUp/DbUp)
- [Cronos](https://github.com/HangfireIO/Cronos) -- cron expression support
- [Couchbase .NET Client](https://github.com/couchbase/couchbase-net-client) -- Couchbase connectivity and DI extensions
- [Parlot](https://github.com/sebastienros/parlot) -- statement parsers across all providers

## Contributing

See [CONTRIBUTING.md](CONTRIBUTING.md) for the build/test/PR flow. We use a trunk-based GitHub flow; please open an issue to discuss substantial changes before sending a PR.

## License

Released under the [MIT License](LICENSE).
