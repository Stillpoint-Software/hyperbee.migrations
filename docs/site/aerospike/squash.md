---
layout: default
title: Squash Aerospike migrations
nav_label: Squash
description: "Replace a range of Aerospike migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: Aerospike Provider
nav_order: 3
---

# Squash Aerospike migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the Aerospike steps.

> **Test the squash on an empty namespace first.** The current release doesn't do that check for you. The generated script also contains `CREATE SET` statements, which only write a log message.

## Before you start

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.Aerospike.Squash
```

The squash tool runs your migrations on a temporary Aerospike container, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Aerospike.Client;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Aerospike;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

public class MigrationHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();

        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        var address = context.ConnectionString.Split( ':' );
        var client = new AsyncClient( address[0], int.Parse( address[1] ) );

        services.AddSingleton<IAsyncClient>( client );
        services.AddSingleton<IAerospikeClient>( client );

        services.AddAerospikeMigrations( options =>
        {
            options.Assemblies = [typeof( MigrationHost ).Assembly];
            context.OverrideOptions?.Invoke( options );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
```

Keep the `OverrideOptions` line. The tool uses it to stop at the end of the range.

A new container can refuse the first connection. The sample project's `AerospikeMigrationsHost` tries again until the server is ready, so copy that version if you see connection errors.

## Create the squash

The squash tool isn't on NuGet. Run it from a clone of the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):

```shell
dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash \
    --provider aerospike \
    --connection "localhost:3000" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --provider-option namespace=test \
    --fleet-manifest ./fleet.yml
```

| Option | Meaning |
|--------|---------|
| `--connection` | An existing server, as `host:port`. The tool only reads its version and settings. |
| `--range` | The first and last version to replace. |
| `--name` | The name of the output files. The default is `Squash_` and the last version. |
| `--output` | The folder for the output files. |
| `--assembly` | The compiled migration project. |
| `--scan-source` | The source of the migration project. The tool stops if a migration writes data and has neither `[DataMigration]` nor `[StructuralOnly]`. To skip the scan, pass `--no-scan="<reason>"` instead. |
| `--fleet-manifest` | Your environments. The tool stops if one of them is partway through the range. To skip the check, pass `--no-fleet-manifest="<reason>"` instead. |
| `--provider-option namespace=<name>` | The namespace that your migrations change. The default is `test`. |

A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.pql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      namespace: test
      migration-set: SchemaMigrations
```

Set `namespace` and `migration-set` if the environment's ledger isn't in `test.SchemaMigrations`.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Secondary indexes.**
- **The names of the sets**, as `CREATE SET` statements. Aerospike creates a set with its first record.
- **Not your data.** If the range added records that a new database needs, add them in a `[DataMigration]` after the squash.

## Add the squash migration

The format of the generated file may change in a coming release, so this page doesn't show the class yet.

Keep the original migrations in the project after you add the squash. The current release stops with `MigrationLoadException` if a replaced version is missing from the assembly. See [Current limits](../squashing-migrations.html#current-limits).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [Aerospike reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Aerospike.Samples)
