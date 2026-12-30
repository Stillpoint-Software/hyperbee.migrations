---
layout: default
title: Squash DynamoDB migrations
nav_label: Squash
description: "Replace a range of DynamoDB migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: DynamoDB Provider
nav_order: 3
---

# Squash DynamoDB migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the DynamoDB steps.

## Before you start

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.DynamoDB.Squash
```

The squash tool runs your migrations on temporary DynamoDB Local containers, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Amazon.DynamoDBv2;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.DynamoDB;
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

        services.AddSingleton<IAmazonDynamoDB>( _ => DynamoDBClientFactory.Create( context.ConnectionString ) );

        services.AddDynamoDBMigrations( options =>
        {
            options.Assemblies = [typeof( MigrationHost ).Assembly];
            context.OverrideOptions?.Invoke( options );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
```

Keep the `OverrideOptions` line. The tool uses it to stop at the end of the range.

Create the client from `context.ConnectionString`, as above. A call to any other address is stopped before it is sent, so a squash can't reach your AWS account.

## Create the squash

The squash tool isn't on NuGet. Run it from a clone of the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):

```shell
dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash \
    --provider dynamodb \
    --connection "Region=us-east-1" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --fleet-manifest ./fleet.yml
```

| Option | Meaning |
|--------|---------|
| `--connection` | Required by the command, but the tool doesn't connect to it. The connections of your environments are in the fleet manifest. |
| `--range` | The first and last version to replace. |
| `--name` | The name of the output files. The default is `Squash_` and the last version. |
| `--output` | The folder for the output files. |
| `--assembly` | The compiled migration project. |
| `--scan-source` | The source of the migration project. The tool stops if a migration writes data and has neither `[DataMigration]` nor `[StructuralOnly]`. To skip the scan, pass `--no-scan="<reason>"` instead. |
| `--fleet-manifest` | Your environments. The tool stops if one of them is partway through the range. To skip the check, pass `--no-fleet-manifest="<reason>"` instead. |
| `--provider-option image=<image>` | Another Docker image for the temporary databases. |

A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.pql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      table-name: myapp_migrations
```

Set `table-name` if the environment's ledger table isn't `migration_ledger`.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Only what the range adds or changes.** A new environment runs the migrations before the range first, then the squash. If the range starts at your first migration, the file has every table.
- **[Table statements](statements.html)** for tables, indexes, and times to live.
- **Encryption, table class, warm throughput, tags, and resource policies**, as your migrations asked for them. DynamoDB Local doesn't store these, so the tool reads them from the requests.
- **Not your items.** If the range added items, the summary lists the tables. Add items that a new environment needs in a `[DataMigration]` after the squash.
- **Not the ledger table.** The runner creates that.

Before it writes the file, the tool applies the squash to a new database and compares the result with the original migrations. If they differ, the command fails and shows the difference.

What the tool can't squash:

- **Changes that DynamoDB can't make in place are refused:** a different key schema, a different time to live attribute, or different tags or local indexes on a table from an earlier migration. Start the range at or before the migration that created the table.
- **Features that DynamoDB Local lacks**, such as global table replicas, point-in-time recovery, or tags set by a separate call. Leave those migrations out of the range.

## Add the squash migration

Put the file in the folder of a new migration, and list the versions that it replaces. The version must be new, so it can't be one of the replaced versions:

```csharp
using Hyperbee.Migrations.Providers.DynamoDB.Resources;

[Migration( 3001, Replaces = new long[] { 1000, 2000, 3000 } )]
public class Squash_3000( DynamoDBResourceRunner<Squash_3000> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "Squash_3000.pql", cancellationToken );
}
```

The file belongs in `Resources/3001-Squash_3000/Squash_3000.pql`. A database that already has every version in `Replaces` records the squash without running it.

You can delete the original migrations once every environment has applied the squash. See [Remove the originals](../squashing-migrations.html#5-remove-the-originals).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [DynamoDB reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.DynamoDB.Samples)
