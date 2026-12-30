---
layout: default
title: Couchbase Provider
description: "Set up the Couchbase provider: cluster registration, options, N1QL statements, seed documents, locking, rollback, and squash support."
nav_order: 10
---

# Couchbase Provider

The `Hyperbee.Migrations.Providers.Couchbase` package provides Couchbase support for Hyperbee Migrations. It manages buckets, scopes, collections, indexes, and document seeding through both code and resource-based migrations using an N1QL-flavored statement grammar. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.Couchbase
```

Resource files (statement JSON, seed documents) ship as embedded resources from the migration project's csproj.

## Configuration

Register the Couchbase cluster (via `Couchbase.Extensions.DependencyInjection`) and the migration services with the DI container:

```csharp
services.AddCouchbase( options =>
{
    options.ConnectionString = "couchbase://localhost";
    options.UserName         = "Administrator";
    options.Password         = "password";
} );

services.AddCouchbaseMigrations( options =>
{
    options.BucketName     = "sample";          // required
    options.ScopeName      = "migrations";      // default
    options.CollectionName = "ledger";          // default
    options.LockName       = "migration-lock";  // required while locking is on
} );
```

### Ledger serialization

Migration ledger documents are written and read with a serializer the provider owns, not with the one configured on `ClusterOptions.Serializer`. This is deliberate: squash reconciliation queries the ledger with N1QL, which names fields as text, so those names have to be a library guarantee rather than a consequence of your cluster configuration.

If you use the stock Couchbase serializer, which is the default, this changes nothing. If you set a custom `ClusterOptions.Serializer`, note that:

- Your setting still applies to all of your own documents. Only the ledger is pinned.
- Ledger documents are written in the canonical camelCase shape regardless.
- Squash reconciliation works. Before this was pinned, a custom serializer silently broke it, because the N1QL field names no longer matched what the writer produced.

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| BucketName | string | (required) | Bucket the ledger and lock documents live in. Created on first run if it does not exist. |
| ScopeName | string | "migrations" | Scope under the bucket. Created on first run. |
| CollectionName | string | "ledger" | Collection under the scope holding `MigrationRecord` documents and the lock document. |
| ClusterReadyTimeout | TimeSpan | 5 minutes | Time `CouchbaseBootstrapper` waits for the cluster, bucket, and N1QL service to become healthy at startup. |
| ProvisionRetryInterval | TimeSpan | 1 second | Backoff between bucket/scope/collection provisioning probes. |
| ProvisionAttempts | int | 30 | Maximum provisioning probes before bootstrap fails loudly. |
| LockingEnabled | bool | true | Take the distributed lock before running. Turn it off only for tests that own their database. |
| LockName | string | (required) | Document key used for the lock record under the ledger collection. It has no default, so set it unless `LockingEnabled` is false. |
| LockMaxLifetime | TimeSpan | 1 hour | Hard cap on how long any single runner may hold the lock. |
| LockExpireInterval | TimeSpan | 5 minutes | Lock-document expiry written on each heartbeat (the safety TTL if a runner crashes). |
| LockRenewInterval | TimeSpan | 2 minutes | How often the holding runner renews the lock heartbeat (must be smaller than `LockExpireInterval`). |

For multi-provider hosts (e.g. Couchbase + MongoDB in the same app), resolve the typed runner `CouchbaseMigrationRunner` rather than the base `MigrationRunner`. See [Multi-Provider Hosts](multi-provider-hosts.html) for the registration and invocation pattern.

## Resource layout

A migration's resources live in a folder named after the migration class (or version). Statements live in `statements.json`; seed documents (optional) live in `<bucket>/<scope>/<key>.json` subfolders.

```
Resources/
  1000-CreateInitialSchema/
    statements.json
    sample/
      statements.json
      _default/
        ccuser001.json
        ccuser002.json
  2000-AddSecondaryIndexes/
    sample/
      statements.json
```

Mark each file `EmbeddedResource` in the project file:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\1000-CreateInitialSchema\statements.json" />
  <EmbeddedResource Include="Resources\1000-CreateInitialSchema\sample\statements.json" />
  <EmbeddedResource Include="Resources\1000-CreateInitialSchema\sample\_default\ccuser001.json" />
  <EmbeddedResource Include="Resources\2000-AddSecondaryIndexes\sample\statements.json" />
</ItemGroup>
```

## Statement grammar

Statements use an N1QL (SQL++) flavored syntax. Statement keywords are case-insensitive. Identifiers may be plain (`sample`, `idx_users_email`) or backtick-quoted (`` `sample` ``) for names containing characters the plain-form parser does not accept. The grammar covers the keyspace and index lifecycle operations that make sense as migrations.

### Statement file format

The runner accepts two file shapes. The script form (`.pql`) is the recommended default for new migrations (see [Resource migrations](resource-migrations.html)); the JSON-array form (`.statements.json`) is the original wrapper and is supported indefinitely. Both parse to the same statement list.

Script form (`Resources/2000-AddSecondaryIndexes/sample/statements`):

```
-- Deferred build: each CREATE INDEX adds the index but doesn't build it
-- yet. The trailing BUILD INDEX kicks all deferred indexes off in one batch.

CREATE INDEX `idx_users_email`  ON `sample`(`email`)  WHERE `userId` IS NOT MISSING USING GSI WITH {'defer_build':true};
CREATE INDEX `idx_users_active` ON `sample`(`active`) WHERE `userId` IS NOT MISSING USING GSI WITH {'defer_build':true};

BUILD INDEX ON `sample` ( ( SELECT RAW name FROM system:indexes WHERE keyspace_id = 'sample' AND state = 'deferred' ));
```

JSON-array form (`Resources/2000-AddSecondaryIndexes/sample/statements.json`):

```json
{
  "statements": [
    { "statement": "CREATE INDEX `idx_users_email`  ON `sample`(`email`)  WHERE `userId` IS NOT MISSING USING GSI WITH {'defer_build':true}" },
    { "statement": "CREATE INDEX `idx_users_active` ON `sample`(`active`) WHERE `userId` IS NOT MISSING USING GSI WITH {'defer_build':true}" },
    { "statement": "BUILD INDEX ON `sample` ( ( SELECT RAW name FROM system:indexes WHERE keyspace_id = 'sample' AND state = 'deferred' ))" }
  ]
}
```

The script form supports `--`/`//` line comments and `/* ... */` block comments; statements are terminated by `;`. See [Resource Migrations](resource-migrations.html) for the cross-provider details.

### Statement summary

| Family | Form |
|--------|------|
| Bucket lifecycle | `CREATE BUCKET <name> [TYPE <type>] [RAMQUOTA <mb>] [FLUSH ENABLED] [REPLICAS <n>] [WITH {<settings>}]` |
|                  | `DROP BUCKET <name>` |
| Scope lifecycle | `CREATE SCOPE <bucket>.<scope>` |
|                 | `DROP SCOPE <bucket>.<scope>` |
| Collection lifecycle | `CREATE COLLECTION <bucket>.<scope>.<collection>` |
|                      | `DROP COLLECTION <bucket>.<scope>.<collection>` |
| Index lifecycle | `CREATE PRIMARY INDEX [<name>] ON <keyspace> [USING GSI] [WITH {...}]` |
|                 | `CREATE INDEX <name> ON <keyspace>(<fields>) [WHERE ...] [USING GSI] [WITH {...}]` |
|                 | `BUILD INDEX ON <keyspace> ( <subquery> )` |
|                 | `DROP INDEX <keyspace>.<name>` |
| Records | `UPDATE <keyspace> SET ...` (data fix-ups) |

The full N1QL surface is intentionally NOT supported. For arbitrary N1QL (joins, aggregations, complex expressions), inject `IClusterProvider` and run a code migration -- see below.

```json
{
  "statements": [
    { "statement": "CREATE BUCKET `sample` TYPE Couchbase RAMQUOTA 100 FLUSH ENABLED" },
    { "statement": "CREATE PRIMARY INDEX `idx_sample_primary` ON `sample` WITH {'defer_build':true}" },
    { "statement": "BUILD INDEX ON `sample` ( ( SELECT RAW name FROM system:indexes WHERE keyspace_id = 'sample' AND state = 'deferred' ));" }
  ]
}
```

## Seed documents

Seed documents are JSON files stored at `<bucket>/<scope>/<key>.json`. The filename (without extension) becomes the Couchbase document key; the file body becomes the document content as-is.

```
Resources/1000-CreateInitialSchema/
  sample/_default/
    ccuser001.json
    ccuser002.json
```

Example document (`sample/_default/ccuser001.json`):

```json
{
  "userId": 1,
  "name":   "Alice Smith",
  "email":  "alice@example.com",
  "active": true
}
```

The resource runner discovers documents by walking the `<bucket>/<scope>` path passed to `DocumentsFromAsync`; each `.json` file becomes one document under the matching collection.

## Code migration example

Inject `IClusterProvider` to interact with Couchbase directly when the operation is outside the supported grammar:

```csharp
[Migration( 3000 )]
public class SeedData( IClusterProvider clusterProvider, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        logger.LogInformation( "Seeding additional data via code migration" );

        var cluster    = await clusterProvider.GetClusterAsync().ConfigureAwait( false );
        var bucket     = await cluster.BucketAsync( "sample" ).ConfigureAwait( false );
        var collection = bucket.DefaultCollection();

        await collection.UpsertAsync( "user::003", new
        {
            userId = 3,
            name   = "Bob Johnson",
            email  = "bob@example.com",
            active = true
        } ).ConfigureAwait( false );
    }
}
```

## Resource migration example

Use `CouchbaseResourceRunner<T>` to execute embedded resource files. `StatementsFromAsync` runs the N1QL-flavored statements; `DocumentsFromAsync` writes seed documents.

```csharp
[Migration( 1000 )]
public class CreateInitialSchema( CouchbaseResourceRunner<CreateInitialSchema> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.StatementsFromAsync( [
            "statements.json",
            "sample/statements.json"
        ], cancellationToken );

        await runner.DocumentsFromAsync( [
            "sample/_default"
        ], cancellationToken );
    }
}
```

## Locking semantics

The provider uses a Couchbase document on the ledger collection as a distributed lock (provider-native locking). Acquisition uses `Couchbase.Extensions.Locks.RequestMutexAsync`, which writes a TTL-bearing document with a CAS-protected create. The holding runner auto-renews the lock at `LockRenewInterval`; if the runner crashes, the document expires after `LockExpireInterval` and the next runner's acquisition succeeds. `LockMaxLifetime` caps total wall-clock hold so a hung migration cannot lock forever -- when reached, the in-flight migration is canceled cleanly via the cancellation token.

The migration ledger and the lock share the same collection (`<bucket>.<scope>.<collection>`); both are created on first run.

## Rollback

Each statement entry in `statements.json` may carry an optional `rollback` field. UpAsync runs `statement` fields in declaration order; DownAsync runs `rollback` fields in reverse declaration order.

```json
{
  "statements": [
    {
      "statement": "CREATE INDEX idx_users_active ON `sample`(`active`) USING GSI WITH {'defer_build':true}",
      "rollback":  "DROP INDEX `sample`.idx_users_active"
    }
  ]
}
```

For code migrations, override `DownAsync` and reverse the operations explicitly. Couchbase has no transactional DDL boundary -- a partial failure mid-migration leaves earlier statements applied. Use the rollback field on each statement so DownAsync can undo what UpAsync accomplished. Document upserts are idempotent on retry; bucket and scope creates are not -- pair them with conditional checks or rely on the ledger to skip already-succeeded runs.

## Squash support

`hyperbee-migrations squash --provider couchbase` turns a range of migrations into one `.pql` file. The file holds:

- **Only what the range adds.** A new cluster runs the migrations before the range first, then the squash. When the range starts at your first migration, the file holds the whole structure.
- **Every bucket, scope, collection, and index,** in all buckets that the migrations create. An index that was created deferred and built later gets both statements.
- **Not the migration ledger.** The runner creates that.

Before anything is written, the squash is applied to a new cluster, and the result must match the original migrations exactly. If it does not, the command fails and shows the difference. The command starts several Couchbase containers one after another, so allow several minutes.

Run the file from the squash migration:

```csharp
[Migration( 2001, Replaces = new long[] { 1000, 2000 } )]
public class Squash_2001( CouchbaseResourceRunner<Squash_2001> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "Squash_2001.pql", cancellationToken );
}
```

What to watch for:

- **Documents are not carried over.** When a new cluster needs documents that the range inserted, insert them in a `[DataMigration]` after the squash.
- **Changing an earlier object is refused.** If the range alters or drops something that an earlier migration created, start the range at or before that migration.
- **Search indexes and query functions are refused.** Create them in a migration outside the range. Eventing functions and users are not looked at.
- **The containers run Couchbase Community Edition.** A migration that needs an Enterprise feature, such as `num_replica`, partitioned indexes, or Magma storage, fails there, and so does the command.
- **`--provider-option` settings for your own cluster:** `bucket-name` (required), `username`, `password`, and `mgmt-port`. The fleet manifest takes the same names under `topology`, and also `scope-name` and `collection-name` when your ledger is not `migrations.ledger`.

**Parameterized N1QL classification:** `Cluster.QueryAsync` / `AnalyticsQueryAsync` call-sites are treated as default-deny by both the data-op classifier and the Roslyn-based `CouchbaseMigrationSourceScanner` -- source-only inspection cannot resolve the SQL value reliably (variables, interpolation, builders), so operators annotate explicitly with `[DataMigration]` or `[StructuralOnly]`.

See [Squashing migrations](squashing-migrations.html) for the cross-provider squash CLI + workflow.

## Production deployment

The companion runner project (`runners/Hyperbee.MigrationRunner.Couchbase`) is the recommended deployment shape. It binds the same `Migrations:*` configuration keys used by the in-process runner and is published as a Docker image alongside the other Hyperbee runners. See [Runners](runners.html) for CLI flags, the standard `appsettings.json` layout, and the `Migrations:FromAssemblies` / `Migrations:FromPaths` discovery shape.

A typical environment configuration:

```json
{
  "Couchbase": {
    "ConnectionString": "couchbase://couchbase.internal",
    "UserName":         "migrator",
    "Password":         "..."
  },
  "Migrations": {
    "BucketName":      "app",
    "ScopeName":       "migrations",
    "CollectionName":  "ledger",
    "LockingEnabled":  true,
    "FromAssemblies":  ["Acme.App.Migrations"]
  }
}
```

## Samples

`runners/samples/Hyperbee.Migrations.Couchbase.Samples` ships sample migrations covering the supported statement surface plus seed-document and code-migration patterns:

- `1000-CreateInitialSchema` -- `CREATE BUCKET`, `CREATE PRIMARY INDEX` with `defer_build`, `BUILD INDEX`, and `DocumentsFromAsync` for seeded users
- `2000-AddSecondaryIndexes` -- multiple `CREATE INDEX` statements with partial-index `WHERE` clauses
- `3000-SeedData` -- code-migration pattern using `IClusterProvider` directly
