---
layout: default
title: OpenSearch reference
nav_label: Reference
description: "OpenSearch provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: OpenSearch Provider
nav_order: 4
---

# OpenSearch reference

## Requirements

- OpenSearch 2.0 or later, or Amazon OpenSearch Service.
- A user that can create the ledger and lock indices, and change what your migrations use.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddOpenSearchMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| LedgerIndex | `string` | `.migrations` | The ledger index. |
| LockIndex | `string` | `.migrations-lock` | The lock index. |
| LockName | `string` | `migration_lock` | The id of the lock document. |
| LockRenewInterval | `TimeSpan` | 30 seconds | How often the runner renews the lock. |
| LockStaleAfter | `TimeSpan` | 60 seconds | When another runner may take over a lock that isn't renewed. It must be at least twice `LockRenewInterval`. |
| LockMaxLifetime | `TimeSpan` | 1 hour | The longest run. After that, the runner cancels the migration. |
| ClusterHealthThreshold | `ClusterHealthThreshold` | `Yellow` | The health that the cluster must reach. |
| WaitMode | `WaitMode` | `PerStatement` | When to [wait for the cluster](#wait-mode) after a change. |
| ImplicitWaitTimeout | `TimeSpan` | 30 seconds | The time limit for one such wait. |
| RequireUnsafeJustification | `bool` | `false` | Changes nothing at present. `UNSAFE` and `NO WAIT` always need a reason. |
| ActiveContext | `string` | none | The [contexts](resource-migrations.html#run-a-file-in-some-environments) of this environment, separated by commas. |
| ContextResolutionPolicy | `ContextResolutionPolicy` | `SkipIfUnset` | What to do with a file that has a context when `ActiveContext` isn't set: skip it, or throw (`RequireExplicit`). |
| AssumeIndicesExist | `bool` | `false` | Don't create the ledger and lock indices. |

These options are the same for every provider:

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Assemblies | `IList<Assembly>` | the calling assembly | Where to look for migrations. |
| Direction | `Direction` | `Up` | `Down` calls `DownAsync` in reverse version order and removes the records. |
| ToVersion | `long` | `0` (all) | The last version to run. |
| Profiles | `IList<string>` | none | The active [profiles](../concepts.html#profiles). |
| LockingEnabled | `bool` | `true` | Take the lock before running. Turn it off only for tests that own their database. |
| ForceResume | `bool` | `false` | Run a migration again after an [interrupted run](#when-a-migration-fails). |

### Production defaults

`WithProductionDefaults()` changes four defaults. Your own settings still win.

| Option | Default | With `WithProductionDefaults()` |
|--------|---------|---------------------------------|
| ClusterHealthThreshold | `Yellow` | `Green` |
| WaitMode | `PerStatement` | `PerMigration` |
| RequireUnsafeJustification | `false` | `true` |
| ContextResolutionPolicy | `SkipIfUnset` | `RequireExplicit` |

```csharp
services
    .WithProductionDefaults()
    .AddOpenSearchMigrations( options =>
    {
        options.ActiveContext = "production";
    } );
```

A cluster with one node never becomes green if an index has replicas, so don't use these defaults there.

### Wait mode

After a statement changes the cluster, the provider can wait until the cluster is healthy again.

| `WaitMode` | When it waits |
|------------|---------------|
| `PerStatement` | After each change, for that index. |
| `PerMigration` | Once, at the end of each script, for all changed indices. This is faster for long migrations. |
| `Off` | Only for a [`WAIT FOR`](statements.html#wait-for) statement. |

This applies to `CREATE INDEX`, `REINDEX`, `ALIAS SWAP`, `UPDATE SETTINGS`, and `APPLY POLICY`. To skip the wait for one statement, add [`NO WAIT`](statements.html#no-wait).

## Authentication

Call `AddOpenSearchClient` or `AddOpenSearchAwsClient`, not both.

| `auth.Mode` | Set these |
|-------------|-----------|
| `Anonymous` (default) | Nothing. Only for development. |
| `Basic` | `UserName`, `Password` |
| `ApiKey` | `ApiKeyId`, `ApiKey` |
| `ClientCertificate` | `ClientCertificatePath` and `ClientCertificatePassword`, or `ClientCertificate` |

```csharp
services.AddOpenSearchClient( new Uri( "https://opensearch.example.com:9200" ), auth =>
{
    auth.Mode = OpenSearchAuthenticationMode.ApiKey;
    auth.ApiKeyId = "migrations";
    auth.ApiKey = apiKey;
} );
```

A missing setting fails at startup, with a message that names it. To read the address and the settings from configuration, use `services.AddOpenSearchClient( configuration )`. It reads `OpenSearch:ConnectionString` and `OpenSearch:Authentication`.

### Amazon OpenSearch Service

Add the package `Hyperbee.Migrations.Providers.OpenSearch.Aws`, and register the client that signs requests with SigV4:

```csharp
using Hyperbee.Migrations.Providers.OpenSearch.Aws;

services.AddOpenSearchAwsClient( new Uri( "https://my-domain.us-east-1.es.amazonaws.com" ), aws =>
{
    aws.Region = "us-east-1";
    aws.Service = "es"; // "aoss" for OpenSearch Serverless
} );
```

It uses the standard AWS credential chain: environment variables, a profile, or the role of the machine. To choose the credentials yourself, set `aws.Credentials`.

### Client settings

Both methods take a third argument for the `ConnectionSettings` of the client. It runs last, so your settings win:

```csharp
services.AddOpenSearchClient(
    new Uri( "https://opensearch.example.com:9200" ),
    auth =>
    {
        auth.Mode = OpenSearchAuthenticationMode.Basic;
        auth.UserName = "admin";
        auth.Password = password;
    },
    settings => settings
        .RequestTimeout( TimeSpan.FromMinutes( 2 ) )
        .MaximumRetries( 5 ) );
```

Use it for timeouts, retries, a proxy, or a certificate check for a development cluster. Migrations don't need a `DefaultMappingFor` or a default index.

**Keep camelCase field names.** The ledger index accepts only those, so registration fails if you change the serializer or `DefaultFieldNameInferrer` for the whole client. To change the names for your own types, use `DefaultMappingFor<T>()`.

## Configuration keys

`AddOpenSearchMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.OpenSearch`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.OpenSearch) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "OpenSearch": {
    "ConnectionString": "https://localhost:9200",
    "Authentication": {
      "Mode": "Basic",
      "UserName": "admin",
      "Password": "password"
    }
  },
  "Migrations": {
    "LedgerIndex": ".migrations",
    "LockIndex": ".migrations-lock",
    "LockName": "migration_lock",
    "Lock": {
      "Enabled": true
    },
    "FromPaths": ["./MyApp.Migrations.dll"]
  }
}
```

**The file in the repository sets `Lock:Enabled` to `false`.** Set it to `true` if more than one runner can start at the same time. The runner has no settings for the other options, such as `ActiveContext`, and it doesn't include the AWS package.

Command-line flags override the file:

```shell
dotnet Hyperbee.MigrationRunner.OpenSearch.dll \
    --file ./MyApp.Migrations.dll \
    --connection "https://localhost:9200" \
    --user admin \
    --password password
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `OpenSearch:ConnectionString` |
| `--auth-mode` | | `OpenSearch:Authentication:Mode` |
| `--user` | `-u` | `OpenSearch:Authentication:UserName` |
| `--password` | | `OpenSearch:Authentication:Password` |
| `--api-key-id` | | `OpenSearch:Authentication:ApiKeyId` |
| `--api-key` | | `OpenSearch:Authentication:ApiKey` |
| `--client-cert` | | `OpenSearch:Authentication:ClientCertificatePath` |
| `--client-cert-password` | | `OpenSearch:Authentication:ClientCertificatePassword` |
| `--ledger` | | `Migrations:LedgerIndex` |
| `--lock` | | `Migrations:LockIndex` |
| `--lock-name` | | `Migrations:LockName` |
| `--force-resume` | | `Migrations:ForceResume` |

The runner logs a failed migration and still exits with code 0, so a pipeline has to check the log. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one document in the `.migrations-lock` index.

- **Only one runner can create the document**, so two runners can't both get the lock.
- **The runner renews it** every `LockRenewInterval`. If another runner has taken the lock over, the current migration is canceled.
- **A run can't take longer than `LockMaxLifetime`.** After that, the runner cancels the migration, and the run fails with `MigrationLockExpiredException`. For a long reindex, set it higher.
- **After a crash**, another runner may take the lock over after `LockStaleAfter`. To release it sooner, confirm that no runner is active, then run `DELETE /.migrations-lock/_doc/migration_lock`.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

The provider creates both indices on the first run. Each migration has one document in the `.migrations` index:

| Field | Contents |
|-------|----------|
| `id` | The id of the migration. |
| `runOn` | When it ran. |
| `direction` | `Up` or `Down`. |
| `status` | `succeeded`, `failed`, or `partially_rolled_back`. |
| `appliedBy` | The machine and the process that ran it. |
| `error` | What went wrong, if anything. |
| `failedStatementIndex` | The undo statement that failed, if any. |

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

The OpenSearch provider can't undo a group of schema changes, so a migration that stops partway leaves its earlier changes in place. The runner puts an in-progress mark in the ledger before each migration, and the next run stops with `MigrationInterruptedException` if it finds one.

1. Check what the migration changed before it stopped, and correct it if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add `[StructuralOnly]` to its class. The runner then runs it again without asking.

### When an undo fails

If a statement in a [down script](resource-migrations.html#undo-a-migration) fails, the ledger marks the migration as `partially_rolled_back`. The next run stops with `OpenSearchPartialRollbackException`, up or down. Correct the cluster by hand, then run once with `ForceResume`.

## Samples

[`runners/samples/Hyperbee.Migrations.OpenSearch.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.OpenSearch.Samples) is a complete migration project:

- `1000-CreateInitialIndex` creates an index and waits for it.
- `2000-AliasSwapReindexHandComposed` moves an alias to a new index.
- `3000-ComponentAndIndexTemplate` creates templates.
- `4000-IsmPolicyAndApply` creates an ISM policy and attaches it.
- `5000-ConditionalVersion` uses `WHEN VERSION`.
- `6000-MigrateIndexComposite` uses `MIGRATE INDEX`.
- `7000-ReversibleAlias` has an up script and a down script.
- `8000-UnsafeReindex` overwrites documents with `REINDEX UNSAFE`.
- `9000-ForwardAttachmentLifecycle` sets up a policy and an alias for future indices.
- `9001-OngoingPolicyReconciliation` attaches the current policy on every run.
- `OpenSearchMigrationsHost` is the `IMigrationHost` for the squash tool.
