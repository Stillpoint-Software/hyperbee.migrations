---
layout: default
title: Squash Couchbase migrations
nav_label: Squash
description: "Replace a range of Couchbase migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: Couchbase Provider
nav_order: 3
---

# Squash Couchbase migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the Couchbase steps.

> **Existing databases only, for now.** The file that the current release generates is a JSON description of the database. The runner can't run it, so the squash fails on a new database. A database that already has every replaced migration is not affected, because it records the squash without running it. Don't rely on a Couchbase squash for new databases until this is fixed.

## Before you start

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.Couchbase.Squash
```

The squash tool runs your migrations on a temporary Couchbase container, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Couchbase;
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

        // The tool passes the bucket and the port of the temporary cluster.
        var hints = context.ProviderHints ?? new Dictionary<string, string>();

        services.AddCouchbase( options =>
        {
            options.WithConnectionString( context.ConnectionString );
            options.WithPasswordAuthentication( "Administrator", "password" );

            if ( hints.TryGetValue( "mgmt-port", out var port ) )
                options.BootstrapHttpPort = int.Parse( port );
        } );

        services.AddCouchbaseMigrations( options =>
        {
            options.BucketName = hints.TryGetValue( "bucket-name", out var bucket ) ? bucket : "app";
            options.LockName = "migration-lock";
            options.Assemblies = [typeof( MigrationHost ).Assembly];
            context.OverrideOptions?.Invoke( options );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
```

Keep the `OverrideOptions` line. The tool uses it to stop at the end of the range. `Administrator` and `password` are the credentials of the temporary cluster.

## Create the squash

The squash tool isn't on NuGet. Run it from a clone of the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):

```shell
dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash \
    --provider couchbase \
    --connection "couchbase://localhost" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --provider-option bucket-name=app \
    --provider-option username=Administrator \
    --provider-option password=password \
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
| `--provider-option bucket-name=<name>` | The bucket that your migrations change. Required. |
| `--provider-option username=<name>` | The user for `--connection`. |
| `--provider-option password=<password>` | The password for `--connection`. |
| `--provider-option mgmt-port=<port>` | The management port for `--connection`, if it isn't 8091. |

A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.pql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      bucket-name: app
      scope-name: migrations
      collection-name: ledger
```

**Always set all three names**, also when you use the default scope and collection. `bucket-name` is required. Without the other two, the current release looks in the bucket's default collection, finds no records, and lets the environment pass.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Bucket settings, scopes, and collections.**
- **Indexes**, including whether an index still waits for `BUILD INDEX`.
- **Not your data.** If the range added documents that a new database needs, add them in a `[DataMigration]` after the squash.

## Add the squash migration

The format of the generated file is changing with the fix for the limit above, so this page doesn't show the class yet.

Keep the original migrations in the project after you add the squash. The current release stops with `MigrationLoadException` if a replaced version is missing from the assembly. See [Current limits](../squashing-migrations.html#current-limits).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [Couchbase reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Couchbase.Samples)
