---
layout: default
title: Squash PostgreSQL migrations
nav_label: Squash
description: "Replace a range of PostgreSQL migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: PostgreSQL Provider
nav_order: 3
---

# Squash PostgreSQL migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the PostgreSQL steps.

## Before you start

These steps also work on [CockroachDB and YugabyteDB](#cockroachdb-and-yugabytedb), with a few differences.

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.Postgres.Squash
```

The squash tool runs your migrations on a temporary PostgreSQL container with the same major version as your server, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

public class MigrationHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();

        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSingleton( NpgsqlDataSource.Create( context.ConnectionString ) );

        services.AddPostgresMigrations( options =>
        {
            options.Assemblies = [typeof( MigrationHost ).Assembly];
            context.OverrideOptions?.Invoke( options );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
```

Keep the `OverrideOptions` line. The tool uses it to stop at the end of the range.

## Create the squash

The squash tool isn't on NuGet. Run it from a clone of the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):

```shell
dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash \
    --provider postgres \
    --connection "Host=localhost;Database=app;Username=postgres;Password=secret" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --fleet-manifest ./fleet.yml
```

| Option | Meaning |
|--------|---------|
| `--connection` | An existing database. The tool reads its version, extensions, encoding, and locale. |
| `--range` | The first and last version to replace. |
| `--name` | The name of the output files. The default is `Squash_` and the last version. |
| `--output` | The folder for the output files. |
| `--assembly` | The compiled migration project. |
| `--scan-source` | The source of the migration project. The tool stops if a migration writes data and has neither `[DataMigration]` nor `[StructuralOnly]`. To skip the scan, pass `--no-scan="<reason>"` instead. |
| `--fleet-manifest` | Your environments. The tool stops if one of them is partway through the range. To skip the check, pass `--no-fleet-manifest="<reason>"` instead. |


A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.sql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      schema-name: migration
      table-name: ledger
```

Set `schema-name` and `table-name` if the environment's ledger isn't `migration.ledger`.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Only what the range adds.** A new database runs the migrations before the range first, then the squash. If the range starts at your first migration, the file has the whole structure.
- **The schema, as `pg_dump --schema-only` writes it.** This covers tables, indexes, views, functions, triggers, types, and constraints.
- **The position of each sequence** that the range moved.
- **Not your data.** If the range added rows that a new database needs, add them in a `[DataMigration]` after the squash.
- **Not the ledger.** The runner creates that.

Before it writes the file, the tool applies the squash to a new database and compares the result with the original migrations. If they differ, the command fails and shows the difference.

What the tool can't squash:

- **Changes to something from an earlier migration are refused.** If the range alters or drops it, start the range at or before the migration that created it.
- **`CREATE INDEX CONCURRENTLY` and functions with a `BEGIN ATOMIC` body are refused.**

## Add the squash migration

Put the file in the folder of a new migration, and list the versions that it replaces. The version must be new, so it can't be one of the replaced versions:

```csharp
using Hyperbee.Migrations.Providers.Postgres.Resources;

[Migration( 3001, Replaces = new long[] { 1000, 2000, 3000 } )]
public class Squash_3000( PostgresResourceRunner<Squash_3000> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "Squash_3000.sql", cancellationToken );
}
```

The file belongs in `Resources/3001-Squash_3000/Squash_3000.sql`. A database that already has every version in `Replaces` records the squash without running it.

You can delete the original migrations once every environment has applied the squash. See [Remove the originals](../squashing-migrations.html#5-remove-the-originals).

## CockroachDB and YugabyteDB

The command is the same, also `--provider postgres`. It sees which database it is connected to, and uses containers of that database.

- **A squash fits one database and release.** One for CockroachDB 26.4 does not fit PostgreSQL, YugabyteDB, or CockroachDB 26.3.
- **CockroachDB:** the containers run the version of your server. The schema comes from `SHOW CREATE`, because there is no `pg_dump`.
- **YugabyteDB:** the containers run `yugabytedb/yugabyte:2025.2.9.1-b3`. For another release, name its image: `--provider-option image=yugabytedb/yugabyte:<tag>`. The command stops if the release does not match your server.
- **The first run is slower,** because it downloads the image and starts up to four containers.

## See also

- [Squashing migrations](../squashing-migrations.html)
- [PostgreSQL reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Postgres.Samples)
