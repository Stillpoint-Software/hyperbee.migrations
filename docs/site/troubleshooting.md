---
layout: default
title: Troubleshooting
description: "Common Hyperbee.Migrations errors, what causes them, and how to recover: locks, duplicate versions, interrupted runs, and squashes."
section: Maintaining migrations
nav_order: 4
---

# Troubleshooting

This page covers common runtime errors thrown by Hyperbee.Migrations and its providers, what they mean, and how to recover. Symptoms are organized by the exception or error message you are likely to see in logs.

If you are looking for design-time concepts, see [Concepts](concepts.html). For squash-specific recovery flows, see [Squashing Migrations](squashing-migrations.html).

For an error that comes from one database, see [Provider Errors](troubleshooting-providers.html).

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
   | Cassandra  | 1 hour             | `LockMaxLifetime`    |
   | DynamoDB   | 1 hour             | `LockMaxLifetime`    |
   | MongoDB    | 1 hour             | `LockMaxLifetime`    |
   | MySQL      | 1 hour             | `LockMaxLifetime`    |
   | SQL Server | 1 hour             | `LockMaxLifetime`    |
   | SQLite     | 1 hour             | `LockMaxLifetime`    |

3. **Release it by hand** if you can't wait. First confirm that no runner is active. With the default names:

   - Aerospike: delete the record with key `migration_lock` in the set `SchemaMigrations`.
   - Couchbase: delete the lock document for your `LockName` from the ledger collection.
   - PostgreSQL: `DELETE FROM migration.ledger_lock;`
   - OpenSearch: `DELETE /.migrations-lock/_doc/migration_lock`
   - Cassandra: `DELETE FROM migration.ledger_lock WHERE id = 'lock' IF EXISTS;`
   - DynamoDB: delete the item with the key `ledger_lock` from the ledger table.
   - MongoDB: in the `migration` database, `db.ledger.deleteOne({ _id: 1 })`
   - MySQL: `UPDATE migration_ledger_lock SET owner = NULL;`
   - SQL Server: `DELETE FROM migration.ledger_lock;`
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

See [Recovering from `MidRangeSquashException`](squash-safety.html#recovering-from-midrangesquashexception).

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

PostgreSQL, SQL Server and SQLite run a migration and its ledger row in one transaction, so they roll back instead. On those three, this happens only for squash migrations. CockroachDB and YugabyteDB use the PostgreSQL provider but [do not roll back](postgresql.html#cockroachdb-and-yugabytedb).

**Recovery:**

1. Check what the migration changed before it stopped, and correct the data if needed.
2. Set `options.ForceResume = true` for one run. The runner clears the mark and runs the migration again.
3. Turn `ForceResume` off again.

If a migration is always safe to repeat, add the `[StructuralOnly]` attribute to its class. The runner then runs it again without asking.

---

## Symptom: "Migrations failed but the ledger doesn't show the failed row"

**Cause:** This is by design. The runner records a migration as applied only **after** `UpAsync` returns.

- **PostgreSQL, SQL Server and SQLite** roll the migration back, and the next run starts it again.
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

## Still stuck?

- Re-read the relevant provider page: [Aerospike](aerospike.html), [Cassandra](cassandra.html), [Couchbase](couchbase.html), [DynamoDB](dynamodb.html), [PostgreSQL](postgresql.html), [OpenSearch](opensearch.html), [MongoDB](mongodb.html), [MySQL](mysql.html), [SQL Server](sqlserver.html), [SQLite](sqlite.html).
- Review [Concepts](concepts.html) for the lock/ledger model and runner lifecycle.
- File an issue at the [Hyperbee.Migrations repository](https://github.com/Stillpoint-Software/hyperbee.migrations) with the full exception message, the provider, and the migration class involved.
