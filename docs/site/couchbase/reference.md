---
layout: default
title: Couchbase reference
nav_label: Reference
description: "Couchbase provider reference: options, configuration keys, the standalone runner, locking, the ledger, and what happens when a migration fails."
parent: Couchbase Provider
nav_order: 4
---

# Couchbase reference

## Requirements

- Couchbase Server 7.0 or later, with the data, query, and index services.
- A user that can create buckets, scopes, and collections. If the bucket already exists, the user doesn't need to create one.

[Supported versions](../supported-versions.html) lists the tested server and client versions.

## Options

Set these in `AddCouchbaseMigrations( options => ... )`.

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| BucketName | `string` | none, required | The bucket for the ledger and the lock. |
| ScopeName | `string` | `migrations` | The scope for the ledger and the lock. |
| CollectionName | `string` | `ledger` | The collection for the ledger and the lock. |
| ClusterReadyTimeout | `TimeSpan` | 5 minutes | How long to wait at the start for the cluster, the bucket, and the query service. |
| ProvisionAttempts | `int` | 30 | How often to check whether a new bucket, scope, or collection is ready. |
| ProvisionRetryInterval | `TimeSpan` | 1 second | The time between those checks. |
| LockName | `string` | none, required while locking is on | The key of the lock document. |
| LockExpireInterval | `TimeSpan` | 5 minutes | When the lock expires if the runner stops renewing it. |
| LockRenewInterval | `TimeSpan` | 2 minutes | How often the runner renews the lock. It must be shorter than `LockExpireInterval`. |
| LockMaxLifetime | `TimeSpan` | 1 hour | When the runner stops renewing the lock. |

These options are the same for every provider:

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| Assemblies | `IList<Assembly>` | the calling assembly | Where to look for migrations. |
| Direction | `Direction` | `Up` | `Down` calls `DownAsync` in reverse version order and removes the records. |
| ToVersion | `long` | `0` (all) | The last version to run. |
| Profiles | `IList<string>` | none | The active [profiles](../concepts.html#profiles). |
| LockingEnabled | `bool` | `true` | Take the lock before running. Turn it off only for tests that own their database. |
| ForceResume | `bool` | `false` | Run a migration again after an [interrupted run](#when-a-migration-fails). |



## Configuration keys

`AddCouchbaseMigrations` reads two keys from `IConfiguration`, and adds what it finds to `options.Assemblies`:

| Key | Description |
|-----|-------------|
| `Migrations:FromAssemblies` | Names of assemblies to load. |
| `Migrations:FromPaths` | Paths of assembly files to load. |

Set everything else in code, or use the standalone runner.

### Standalone runner

[`runners/Hyperbee.MigrationRunner.Couchbase`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.Couchbase) is a console application that runs a compiled migration project. It reads `appsettings.json`:

```json
{
  "Couchbase": {
    "ConnectionString": "couchbase://localhost",
    "UserName": "Administrator",
    "Password": "password"
  },
  "Migrations": {
    "BucketName": "app",
    "ScopeName": "migrations",
    "CollectionName": "ledger",
    "Lock": {
      "Enabled": true,
      "Name": "migration-lock",
      "MaxLifetime": 3600,
      "ExpireInterval": 300,
      "RenewInterval": 120
    },
    "FromPaths": ["./MyApp.Migrations.dll"]
  }
}
```

The lock times are in seconds. **The file in the repository sets `Lock:Enabled` to `false`, but the runner takes the lock anyway**, and then needs a lock name that it doesn't get. Set it to `true`.

Command-line flags override the file:

```shell
dotnet Hyperbee.MigrationRunner.Couchbase.dll \
    --file ./MyApp.Migrations.dll \
    --connection "couchbase://localhost" \
    --user Administrator \
    --password password \
    --bucket app
```

| Flag | Short | Setting |
|------|-------|---------|
| `--file` | `-f` | `Migrations:FromPaths` (repeatable) |
| `--assembly` | `-a` | `Migrations:FromAssemblies` (repeatable) |
| `--profile` | `-p` | `Migrations:Profiles` (repeatable) |
| `--connection` | `-cs` | `Couchbase:ConnectionString` |
| `--user` | `-usr` | `Couchbase:UserName` |
| `--password` | `-pwd` | `Couchbase:Password` |
| `--bucket` | `-b` | `Migrations:BucketName` |
| `--scope` | `-s` | `Migrations:ScopeName` |
| `--collection` | `-c` | `Migrations:CollectionName` |

The runner logs a failed migration and still exits with code 0, so a pipeline has to check the log. See [Standalone Runners](../standalone-runners.html) for Docker and environment variables.

## Locking

The lock is one document in the ledger collection. It expires unless the runner renews it.

- **Only one runner can create the document**, so two runners can't both get the lock.
- **The runner renews it** every `LockRenewInterval`, for at most `LockMaxLifetime`. After that, the lock expires, but **the migration goes on**. Set `LockMaxLifetime` longer than your longest run, or a second runner can start before the first one finishes.
- **After a crash**, the lock expires within `LockExpireInterval`. To release it sooner, confirm that no runner is active, then delete the document with your `LockName` as its key.

Without a `LockName`, the run fails with `ArgumentException: Value cannot be null or empty. (Parameter 'name')`.

If another runner holds the lock, `RunAsync` logs a warning and returns without running anything. It does not wait. If your application must not start on an old schema, check for that separately.

## Ledger

Each migration has one document in `<bucket>.migrations.ledger`. The key is the id of the migration. The document holds the time that it ran, a checksum, the kind of record, and the versions that a squash replaces.

The first run creates what is missing: the bucket (100 MB, with flush turned on), the scope, the collection, and their primary indexes. **For production, create the bucket yourself first**, with the memory and the replicas that you need.

If you set your own serializer in `ClusterOptions.Serializer`, it applies to your documents only. The provider always writes the ledger in its own format.

The id of a record is `record.{version}.{class-name}` in lower case. If you rename a migration class, it counts as a new migration and runs again.

## When a migration fails

The Couchbase provider can't undo a group of schema changes, so a migration that stops partway leaves its earlier changes in place. The runner puts an in-progress mark in the ledger before each migration, and the next run stops with `MigrationInterruptedException` if it finds one.

1. Check what the migration changed before it stopped, and correct it if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add `[StructuralOnly]` to its class. The runner then runs it again without asking.

Most scripts are safe to repeat. `CREATE BUCKET` and a named `CREATE INDEX` skip what exists, and seed documents replace an existing document. For `CREATE SCOPE` and `CREATE COLLECTION`, add `IF NOT EXISTS` [after the name](statements.html#create-scope).

## Samples

[`runners/samples/Hyperbee.Migrations.Couchbase.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.Couchbase.Samples) is a complete migration project:

- `1000-CreateInitialSchema` creates a bucket and a primary index with scripts, and writes users from JSON files.
- `2000-AddSecondaryIndexes` creates several indexes, and builds them together.
- `3000-SeedData` uses the SDK from C#.
- `CouchbaseMigrationsHost` is the `IMigrationHost` for the squash tool.
