---
layout: default
title: Squash MongoDB migrations
nav_label: Squash
description: "Replace a range of MongoDB migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: MongoDB Provider
nav_order: 3
---

# Squash MongoDB migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the MongoDB steps.

> **Existing databases only, for now.** The file that the current release generates is a JSON description of the database. The runner can't run it, so the squash fails on a new database. A database that already has every replaced migration is not affected, because it records the squash without running it. Don't rely on a MongoDB squash for new databases until this is fixed.

## Before you start

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.MongoDB.Squash
```

The squash tool runs your migrations on a temporary MongoDB container, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MongoDB;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MongoDB.Driver;

public class MigrationHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();

        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSingleton<IMongoClient>( new MongoClient( context.ConnectionString ) );

        services.AddMongoDBMigrations( options =>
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
    --provider mongodb \
    --connection "mongodb://localhost:27017" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --provider-option database-name=app \
    --fleet-manifest ./fleet.yml
```

| Option | Meaning |
|--------|---------|
| `--connection` | An existing server. The tool only reads its version and settings. |
| `--range` | The first and last version to replace. |
| `--name` | The name of the output files. The default is `Squash_` and the last version. |
| `--output` | The folder for the output files. |
| `--assembly` | The compiled migration project. |
| `--scan-source` | The source of the migration project. The tool stops if a migration writes data and has neither `[DataMigration]` nor `[StructuralOnly]`. To skip the scan, pass `--no-scan="<reason>"` instead. |
| `--fleet-manifest` | Your environments. The tool stops if one of them is partway through the range. To skip the check, pass `--no-fleet-manifest="<reason>"` instead. |
| `--provider-option database-name=<name>` | The database that your migrations change. Required, unless the connection string names it. |
| `--provider-option image=<image>` | Another Docker image for the temporary server. |

A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.pql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      database-name: migration
      collection-name: ledger
```

**Always set `database-name` and `collection-name`** to the environment's ledger, also when you use the default names. Without them, the current release looks in a collection named `migrations`, finds no records, and lets the environment pass.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Collections**, with their validators and time-series settings, and views.
- **Indexes**, with their options.
- **Not your data.** If the range added documents that a new database needs, add them in a `[DataMigration]` after the squash.

## Add the squash migration

The format of the generated file is changing with the fix for the limit above, so this page doesn't show the class yet.

Keep the original migrations in the project after you add the squash. The current release stops with `MigrationLoadException` if a replaced version is missing from the assembly. See [Current limits](../squashing-migrations.html#current-limits).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [MongoDB reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.MongoDB.Samples)
