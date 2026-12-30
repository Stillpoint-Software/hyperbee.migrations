---
layout: default
title: Squash OpenSearch migrations
nav_label: Squash
description: "Replace a range of OpenSearch migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: OpenSearch Provider
nav_order: 3
---

# Squash OpenSearch migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the OpenSearch steps.

> **Existing databases only, for now.** The file that the current release generates is a JSON description of the cluster. The runner can't read it as a script, so the squash can't build a new cluster. A database that already has every replaced migration is not affected, because it records the squash without running it. Don't rely on an OpenSearch squash for new databases until this is fixed.

## Before you start

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.OpenSearch.Squash
```

The squash tool runs your migrations on a temporary OpenSearch container, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.OpenSearch;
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

        services.AddOpenSearchClient( new Uri( context.ConnectionString ) );

        services.AddOpenSearchMigrations( options =>
        {
            options.Assemblies = [typeof( MigrationHost ).Assembly];
            context.OverrideOptions?.Invoke( options );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
```

Keep the `OverrideOptions` line. The tool uses it to stop at the end of the range. The temporary cluster has no sign-in.

## Create the squash

The squash tool isn't on NuGet. Run it from a clone of the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):

```shell
dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash \
    --provider opensearch \
    --connection "http://localhost:9200" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --fleet-manifest ./fleet.yml
```

| Option | Meaning |
|--------|---------|
| `--connection` | An existing cluster. The tool only reads its version and settings. |
| `--range` | The first and last version to replace. |
| `--name` | The name of the output files. The default is `Squash_` and the last version. |
| `--output` | The folder for the output files. |
| `--assembly` | The compiled migration project. |
| `--scan-source` | The source of the migration project. The tool stops if a migration writes data and has neither `[DataMigration]` nor `[StructuralOnly]`. To skip the scan, pass `--no-scan="<reason>"` instead. |
| `--fleet-manifest` | Your environments. The tool stops if one of them is partway through the range. To skip the check, pass `--no-fleet-manifest="<reason>"` instead. |
| `--provider-option image=<image>` | Another Docker image for the temporary cluster. |

A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.pql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      ledger-index: .migrations
```

**Always set `ledger-index`**, also when you use the default name. Without it, the current release looks in an index named `migrations`, finds no records, and lets the environment pass.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Indices**, with their settings and mappings, and aliases.
- **Index templates and component templates.**
- **ISM policies and ingest pipelines.**
- **Not your data.** If the range added documents that a new cluster needs, add them in a `[DataMigration]` after the squash.

## Add the squash migration

The format of the generated file is changing with the fix for the limit above, so this page doesn't show the class yet.

Keep the original migrations in the project after you add the squash. The current release stops with `MigrationLoadException` if a replaced version is missing from the assembly. See [Current limits](../squashing-migrations.html#current-limits).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [OpenSearch reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.OpenSearch.Samples)
