---
layout: default
title: Squash Cassandra migrations
nav_label: Squash
description: "Replace a range of Cassandra migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: Cassandra Provider
nav_order: 3
---

# Squash Cassandra migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the Cassandra steps.

## Before you start

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.Cassandra.Squash
```

The squash tool runs your migrations on temporary single-node Cassandra or ScyllaDB containers, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Cassandra;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Cassandra;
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

        services.AddSingleton<ICluster>( _ => CassandraClusterFactory.Create( context.ConnectionString ) );
        services.AddSingleton( provider => provider.GetRequiredService<ICluster>().Connect() );

        services.AddCassandraMigrations( options =>
        {
            options.Assemblies = [typeof( MigrationHost ).Assembly];
            context.OverrideOptions?.Invoke( options );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
```

Keep the `OverrideOptions` line. The tool uses it to stop at the end of the range.

Connect to `context.ConnectionString`, as above. If the registered session is connected to another server, the tool stops before a migration runs. It can't see a connection that a migration opens itself.

## Create the squash

The squash tool isn't on NuGet. Run it from a clone of the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):

```shell
dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash \
    --provider cassandra \
    --connection "Contact Points=localhost" \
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
| `--provider-option image=<image>` | The server that you use, if it isn't `cassandra:5.0`. An image whose name contains `scylla`, such as `scylladb/scylla:2025.1`, is started as ScyllaDB. |
| `--provider-option datacenter=<name>` | The name of your data center, if it isn't `datacenter1`. |

A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.cql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      keyspace: myapp_migrations
      table-name: ledger
```

Set `keyspace` and `table-name` if the environment's ledger isn't `migration.ledger`.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Only what the range adds or changes.** A new environment runs the migrations before the range first, then the squash. If the range starts at your first migration, the file has the whole schema.
- **Table options only where they differ from the default**, so the script stays short.
- **Not your data.** If the range added rows, the summary lists the tables. Add rows that a new environment needs in a `[DataMigration]` after the squash.
- **Not the ledger.** The runner creates that.

Before it writes the file, the tool applies the squash to a new server and compares the result with the original migrations. If they differ, the command fails and shows the difference.

What the tool can't squash:

- **Changes that Cassandra can't make in place are refused:** another primary key, clustering order, or column type on a table from an earlier migration, or changed fields of a type. Start the range at or before the migration that created it.
- **A keyspace that replicates to several data centers by name**, because the container has only one. Create such keyspaces outside the migrations.
- **Roles, permissions, and triggers.** Leave them out of the range.

## Add the squash migration

Put the file in the folder of a new migration, and list the versions that it replaces. The version must be new, so it can't be one of the replaced versions:

```csharp
using Hyperbee.Migrations.Providers.Cassandra.Resources;

[Migration( 3001, Replaces = new long[] { 1000, 2000, 3000 } )]
public class Squash_3000( CassandraResourceRunner<Squash_3000> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.CqlFromAsync( "Squash_3000.cql", cancellationToken );
}
```

The file belongs in `Resources/3001-Squash_3000/Squash_3000.cql`. A database that already has every version in `Replaces` records the squash without running it.

You can delete the original migrations once every environment has applied the squash. See [Remove the originals](../squashing-migrations.html#5-remove-the-originals).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [Cassandra reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Cassandra.Samples)
