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

Set `ledger-index` if the environment's ledger isn't `.migrations`.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Only what the range adds.** A new cluster runs the migrations before the range first, then the squash. If the range starts at your first migration, the file has the whole structure.
- **Ingest pipelines, indices, aliases, component templates, index templates, and ISM policies**, each as a statement with its JSON body. Scripts inside a body stay as you wrote them.
- **Each index as it is at the end of the range**, including the settings, mappings, and aliases that it got from a template.
- **Not your data.** If the range added documents that a new cluster needs, add them in a `[DataMigration]` after the squash.
- **Not the ledger.** The runner creates that.

Before it writes the file, the tool applies the squash to a new cluster and compares the result with the original migrations. If they differ, the command fails and shows the difference. The tool starts several containers one after another, so allow several minutes.

What the tool can't squash:

- **Changes to something from an earlier migration are refused.** If the range alters or drops it, start the range at or before the migration that created it.
- **These are refused, because they have no statement:** legacy index templates, data streams, search pipelines, stored scripts, persistent cluster settings, and closed indices. Create them in a migration outside the range.

## Add the squash migration

Put the file in the folder of a new migration, and list the versions that it replaces. The version must be new, so it can't be one of the replaced versions:

```csharp
using Hyperbee.Migrations.Providers.OpenSearch.Resources;

[Migration( 3001, Replaces = new long[] { 1000, 2000, 3000 } )]
public class Squash_3000( OpenSearchResourceRunner<Squash_3000> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "Squash_3000.pql", cancellationToken );
}
```

The file belongs in `Resources/3001-Squash_3000/Squash_3000.pql`. A database that already has every version in `Replaces` records the squash without running it.

You can delete the original migrations once every environment has applied the squash. See [Remove the originals](../squashing-migrations.html#5-remove-the-originals).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [OpenSearch reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.OpenSearch.Samples)
