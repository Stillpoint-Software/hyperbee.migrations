---
layout: default
title: Troubleshooting
description: "Common Hyperbee.Migrations errors, what causes them, and how to recover: locks, duplicate versions, interrupted runs, and squashes."
nav_order: 16
---

# Troubleshooting

This page covers common runtime errors thrown by Hyperbee.Migrations and its providers, what they mean, and how to recover. Symptoms are organized by the exception or error message you are likely to see in logs.

If you are looking for design-time concepts, see [Concepts](concepts.html). For squash-specific recovery flows, see [Squashing Migrations](squashing-migrations.html).

---

## Symptom: `DuplicateMigrationException`

```
Hyperbee.Migrations.DuplicateMigrationException: Migration number conflict detected for version number `20260101001500`.
```

**Cause:** Two migrations that are in scope for this run declare the same version. The runner checks this before it runs anything, because the version decides the order.

**Recovery:** Search your source for the version, change one of the two, and rebuild. Version numbers are arbitrary `long` values. A common convention is `yyyyMMddHHmmss`.

**If you renamed a migration class:** this exception is not raised. The record ID contains the class name, so the renamed migration counts as new and runs again. Keep the old class name, or update the record ID in the ledger to `record.{version}.{new-class-name}`, in lower case.

---

## Symptom: `MigrationLoadException` that names a `StartMethod` or `StopMethod`

```
Hyperbee.Migrations.MigrationLoadException: Migration `SeedData` (version 1000) names `development` as its StartMethod, but it has no public method with that name that takes no parameters and returns Task<bool>. For a profile, write `[Migration( 1000, null, null, true, "development" )]`.
```

**Cause:** The second and third arguments of `[Migration]` are method names. `[Migration( 1000, "development" )]` compiles, but it sets a start method, not a profile. The runner checks the names of the migrations it is about to run, and stops before it runs any of them.

**Recovery:** For a profile, use the form in the message. For a lifecycle method, make it public, without parameters, and return `Task<bool>`, or implement [`IContinuousMigration`](continuous-migrations.html).

**If an earlier version hung here:** `Hyperbee.Migrations` 4.1.2 and earlier repeated without end instead. If you stopped that process, the next run can report a [`MigrationInterruptedException`](#symptom-migrationinterruptedexception) for the same migration. With a wrong start method, the migration itself never ran. With a wrong stop method, it may have run many times, so check the data first.

---

## Symptom: `MigrationLockUnavailableException`

```
The migration lock is unavailable. Skipping migrations.
```

**Cause:** Another runner holds the migration lock. The runner catches `MigrationLockUnavailableException`, logs the warning above, and returns without running anything. It does not wait and try again.

This is expected when two pods or containers start at the same time. It is unexpected if a previous runner crashed without releasing the lock.

**Recovery:**

1. **Nothing to do** if another runner is active. That runner applies the migrations. If your application must not start before they are applied, check for that separately.

2. **Wait for the lock to expire** if the holder crashed, and then run again. These are the defaults:

   | Provider   | Lock expires after | Option               |
   |------------|--------------------|----------------------|
   | Aerospike  | 60 seconds         | `LockExpireInterval` |
   | Couchbase  | 5 minutes          | `LockExpireInterval` |
   | OpenSearch | 60 seconds         | `LockStaleAfter`     |
   | PostgreSQL | 1 hour             | `LockMaxLifetime`    |
   | MongoDB    | 1 hour             | `LockMaxLifetime`    |
   | SQLite     | 1 hour             | `LockMaxLifetime`    |

3. **Release it by hand** if you can't wait. First confirm that no runner is active. With the default names:

   - Aerospike: delete the record with key `migration_lock` in the set `SchemaMigrations`.
   - Couchbase: delete the lock document for your `LockName` from the ledger collection.
   - PostgreSQL: `DELETE FROM migration.ledger_lock;`
   - OpenSearch: `DELETE /.migrations-lock/_doc/migration_lock`
   - MongoDB: in the `migration` database, `db.ledger.deleteOne({ _id: 1 })`
   - SQLite: `DELETE FROM migration_ledger_lock;`

**On Couchbase, check `LockName`.** It has no default. While locking is on, a missing name fails with `ArgumentException: Value cannot be null or empty. (Parameter 'name')`.

---

## Symptom: `MigrationLedgerIntegrityException`

```
Hyperbee.Migrations.MigrationLedgerIntegrityException: Ledger row 'record.3000.squash-3000' has Kind=Squash but an empty Replaces set.
```

**Cause:** A ledger row's `Kind` and `Replaces` values don't fit together:

| Kind         | Replaces             |
|--------------|----------------------|
| `Migration`  | empty                |
| `Squash`     | at least one version |
| `Recovery`   | at least one version, and a checksum |
| `InProgress` | empty                |

The usual cause is a change from outside the library: a manual edit, a bad backfill script, or a partial restore.

**Recovery:** Find the row named in the message and compare it with the migration class in source control. Then restore the ledger from a known-good backup, or correct the row.

---

## Symptom: `MidRangeSquashException`

```
Hyperbee.Migrations.MidRangeSquashException: Squash migration version 3000 cannot run: the ledger is in a mid-range state. Missing versions [2500, 3000]; already-applied versions [1000, 2000]. ...
```

**Cause:** The ledger has some, but not all, of the versions that the squash replaces. The squash has not run. The runner stops because running it would repeat work that is already applied.

**Recovery:** The message lists three paths, in order of preference:

1. Restore the ledger from a backup that is older than the partial state.
2. Bring the missing migrations back from version control and run again. The squash is then recorded without running.
3. As a last resort, run `hyperbee-migrations recover from-mid-range` with the token from the message. Do this only after you have checked that the database matches the squashed schema.

See [Recovering from `MidRangeSquashException`](squashing-migrations.html#recovering-from-midrangesquashexception).

---

## Symptom: `MidRangeFleetException`

```
Hyperbee.Migrations.Squash.MidRangeFleetException: Squash generation refused: 1 fleet member(s) are mid-range. ...
```

**Cause:** The squash CLI read the ledger of each environment in the fleet manifest. At least one environment has not reached the end of the range that you want to squash.

**Recovery:** Apply the missing migrations in the environments that the message lists, and run the CLI again. If an environment will never get this squash, remove it from the manifest or add an `accept-stranding` entry. See [Write the fleet manifest](squashing-migrations.html#2-write-the-fleet-manifest).

---

## Symptom: `MigrationInterruptedException`

```
Hyperbee.Migrations.MigrationInterruptedException: Migration [3000] SeedData (`record.3000.seeddata`) was interrupted mid-run on a previous invocation: ...
```

**Cause:** An earlier run started this migration but did not finish it. The migration threw an exception, or the process stopped. The runner does not repeat it, because the part that already ran could be applied twice.

PostgreSQL and SQLite run a migration and its ledger row in one transaction, so they roll back instead. On those two, this happens only for squash migrations. CockroachDB and YugabyteDB use the PostgreSQL provider but [do not roll back](postgresql.html#cockroachdb-and-yugabytedb).

**Recovery:**

1. Check what the migration changed before it stopped, and correct the data if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add the `[StructuralOnly]` attribute to its class. The runner then runs it again without asking.

---

## Symptom: Aerospike "Operation not allowed at this time" (Error 22)

```
AerospikeException: Error 22: FORBIDDEN_OP
```

**Cause:** Server-side `FORBIDDEN_OP`. The most common trigger inside Hyperbee.Migrations is that the namespace has NSUP (namespace supervisor) disabled, which causes Aerospike to reject TTL'd writes. The migration lock and ledger rows are written with TTLs, so they are rejected outright.

**Recovery:**

- **Production / on-prem:** Set `nsup-period > 0` on the namespace in `aerospike.conf`:

  ```
  namespace test {
      nsup-period 120
      ...
  }
  ```

  Restart the Aerospike server.

- **Local Docker:** The `aerospike/aerospike-server` image's default config template only emits `nsup-period` when `DEFAULT_TTL` is set:

  ```shell
  docker run -e DEFAULT_TTL=86400 aerospike/aerospike-server
  ```

  Without this env var, the generated config has NSUP disabled and TTL'd writes will fail.

See [Aerospike](aerospike.html) for full configuration guidance.

---

## Symptom: OpenSearch "Cluster did not converge to GREEN within 180s"

```
Cluster did not converge to GREEN within 180s.
```

**Cause:** A multi-node OpenSearch cluster failed to form. Common causes:

- Insufficient memory. Each node runs a JVM at minimum 512 MB; a 3-node cluster needs at least 1.5 GB free in addition to the OS and any other containers.
- Docker Desktop or container resource limits. Check the configured memory ceiling.
- Network discovery failure. Containers cannot reach each other on the discovery port (default 9300).

**Recovery:**

- **Local:** Check `docker stats` for OOMKilled nodes. Bump Docker Desktop's memory allocation. Verify the compose network has all nodes attached.

- **CI:** This fundamentally does not work on standard GitHub-hosted runners due to memory and CPU limits. Mark cluster-formation tests `[TestCategory("LocalOnly")]` and exclude them from the CI matrix. Run them on a self-hosted runner or locally only.

See [OpenSearch](opensearch.html) and [OpenSearch Template Propagation FAQ](opensearch-template-propagation-faq.html).

---

## Symptom: Couchbase "Scope not found in CB datastore"

```
CouchbaseException: Scope 'app' not found in CB datastore.
```

**Cause:** The bucket/scope/collection was created via the management API, but N1QL has not yet observed it. There is a propagation gap between cluster manager state and query service state.

By default, the Couchbase provider checks up to 30 times, 1 second apart. If you still see this error, your cluster needs longer.

**Recovery:**

1. Increase `CouchbaseMigrationOptions.ProvisionAttempts` and/or `ProvisionRetryInterval` in your DI registration.
2. Check Couchbase server load - high indexing or GC pressure on the query nodes widens the propagation gap.
3. Verify the scope was actually created (Couchbase UI -> Buckets -> Scopes & Collections).

See [Couchbase](couchbase.html) for the full options reference.

---

## Symptom: MongoDB "ResourceLocation Cannot find ..."

```
FileNotFoundException: Cannot find 'Acme.App.Migrations.Resources._2000_AddSecondaryIndexes.statements.json'.
```

or

```
NotSupportedException: Missing required assembly attribute: ResourceLocationAttribute.
```

**Cause:** The migration names a file that is not embedded in the assembly, or the assembly does not say where its resources are.

`DocumentsFromAsync` does not raise an error when a path has no files. If seed documents are missing after a run, check the same things.

**Recovery:**

1. Add the location once per assembly:

   ```csharp
   using Hyperbee.Migrations.Resources;

   [assembly: ResourceLocation( "Acme.App.Migrations.Resources" )]
   ```

2. Check that the `.csproj` embeds the file:

   ```xml
   <ItemGroup>
     <EmbeddedResource Include="Resources\1000-CreateInitialSchema\sample\users\*.json" />
   </ItemGroup>
   ```

3. List the names that are in the assembly, and compare them with the name in the message:

   ```csharp
   var names = typeof(MyMigration).Assembly.GetManifestResourceNames();
   ```

See [Resource Migrations](resource-migrations.html) and [MongoDB](mongodb.html).

---

## Symptom: SQLite "database is locked"

```
Microsoft.Data.Sqlite.SqliteException: SQLite Error 5: 'database is locked'.
```

**Cause:** SQLite allows one writer per file, and the write waited longer than the connection's timeout (30 seconds by default). Inside a migration, the usual cause is a resource script followed by a write on a connection the migration opened itself. The script keeps the write lock until the migration ends.

**Recovery:**

- Move the code that opens its own connection into a separate migration.
- Otherwise, find the other process that is writing to the file, or raise `Default Timeout` in the connection string.

See [SQLite](sqlite.html).

---

## Symptom: PostgreSQL connection failures during bootstrap

```
PostgresException: 42501: permission denied for database app
```

or

```
PostgresException: 42P01: relation "migration.ledger" does not exist
```

**Cause:** The provider creates its schema, ledger table, and lock table in `InitializeAsync`. The configured role therefore needs DDL during bootstrap, plus DML on those tables for steady-state operation.

**Recovery:**

Verify that the role has these grants. The names are the defaults:

```sql
GRANT CREATE ON DATABASE app TO migrations_role;
GRANT USAGE, CREATE ON SCHEMA migration TO migrations_role;
GRANT SELECT, INSERT, UPDATE, DELETE ON migration.ledger, migration.ledger_lock TO migrations_role;
```

To use another schema, set `SchemaName` on `PostgresMigrationOptions`. The role must own the ledger table, because the provider adds missing columns to it.

Also verify that the connection string resolves to the intended host/database. Connection-string typos produce 28P01 (auth) or 3D000 (database does not exist).

See [PostgreSQL](postgresql.html).

---

## Symptom: "Migrations failed but the ledger doesn't show the failed row"

**Cause:** This is by design. The runner records a migration as applied only **after** `UpAsync` returns.

- **PostgreSQL and SQLite** roll the migration back, and the next run starts it again.
- **The other providers, and CockroachDB and YugabyteDB** (which use the PostgreSQL provider), leave an in-progress mark, and the next run stops with [`MigrationInterruptedException`](#symptom-migrationinterruptedexception), unless the migration has the `[StructuralOnly]` attribute.

In both cases, a migration can run more than once:

**Recovery:** Make migrations idempotent so re-runs are safe.

- SQL: `CREATE TABLE IF NOT EXISTS`, `INSERT ... ON CONFLICT DO NOTHING`, `CREATE INDEX IF NOT EXISTS`.
- Couchbase: `CREATE PRIMARY INDEX IF NOT EXISTS`, `UPSERT` instead of `INSERT`.
- MongoDB: `ReplaceOne` with `upsert: true`, or guard with a `findOne` first.
- Aerospike: writes are upserts by default; index creation is idempotent if you check `GetIndexes()` first.
- OpenSearch: `PUT /_index_template/<name>` is idempotent.

If a migration cannot be made idempotent, split it into two migrations so the failure boundary is at a safe checkpoint.

See [Code Migrations](code-migrations.html).

---

## Symptom: "I want to mark a migration as applied without running it"

**Cause:** Not an error - a common operational request. Typically arises when:

- A migration was hand-applied out of band and needs to be marked applied.
- A migration is no longer relevant for new environments but cannot be deleted because old environments still reference it.

**Recovery:** Two supported paths:

1. **Write a no-op migration.** Create a migration class with the appropriate version and an empty `UpAsync` body. The runner records it like any other.

   ```csharp
   [Migration(20260301000000)]
   public class NoOpMigration : Migration
   {
       public override Task UpAsync( CancellationToken ct ) => Task.CompletedTask;
   }
   ```

2. **Custom record store override.** For one-off skips, register a record store that shadows the row. This is intentionally inconvenient - it is not a substitute for proper migration design.

For "mark a range of historical migrations as applied" at scale, use a squash. That is the supported workflow for collapsing migration history.

See [Squashing Migrations](squashing-migrations.html) and [Code Migrations](code-migrations.html).

---

## Symptom: OpenSearch "Index name is null for the given type and no default index is set"

**Cause:** A defect in the OpenSearch provider, versions 3.0.0 and 3.1.0 only. The reconciliation read that starts every run built its `_mget` request body without an explicit index, leaving the OpenSearch client to infer one from the CLR type. Neither `AddOpenSearchClient` nor `AddOpenSearchAwsClient` configures that inference, so the request failed during serialization, before any call reached the cluster.

The full message names `ConnectionSettings.DefaultMappingFor<TDocument>()` and `ConnectionSettings.DefaultIndex()`, which makes it look like missing consumer configuration. It is not. It also has nothing to do with `LedgerIndex`, which is a separate setting and is applied correctly.

It affects every run that discovers at least one migration, including through the standalone runner and the CLI, and it is not specific to AWS.

**Recovery:** Upgrade the provider package to 3.2.0 or later. No configuration change is required.

If you are pinned to 3.0.0 or 3.1.0 and cannot upgrade, the workaround is to declare the mapping yourself on the client you register, matching your configured `LedgerIndex`:

```csharp
var settings = new ConnectionSettings( endpoint )
    .DefaultMappingFor<OpenSearchMigrationRecord>( m => m.IndexName( ".migrations" ) );
```

Remove that once you upgrade. The library no longer relies on type inference for any ledger operation.

See [OpenSearch](opensearch.html).

---

## Symptom: MongoDB squashes never take effect, and replaced migrations keep re-running

**Cause:** A defect in the MongoDB provider, versions 3.0.0 and 3.1.0 only. The query that decides whether a squash already covers a set of versions named one of its fields with a raw string rather than a typed expression, so the name it asked for did not match the name the ledger writer produced. The query matched nothing, every time.

There is no error and no failed run. The only visible effect is that migrations a squash is supposed to subsume are treated as outstanding and run again on every invocation, which is silent unless those migrations are non-idempotent.

**Recovery:** Upgrade the provider package to 3.2.0 or later. Existing ledger rows are unaffected and no data migration is needed. The fix corrects the query to match what was already being written.

To confirm the fix is active, write a squash row and check that `IntersectWithSquashedAsync` returns its replaced versions.

See [Squashing Migrations](squashing-migrations.html) and [MongoDB](mongodb.html).

---

## Still stuck?

- Re-read the relevant provider page: [Aerospike](aerospike.html), [Couchbase](couchbase.html), [PostgreSQL](postgresql.html), [OpenSearch](opensearch.html), [MongoDB](mongodb.html), [SQLite](sqlite.html).
- Review [Concepts](concepts.html) for the lock/ledger model and runner lifecycle.
- File an issue at the [Hyperbee.Migrations repository](https://github.com/Stillpoint-Software/hyperbee.migrations) with the full exception message, the provider, and the migration class involved.
