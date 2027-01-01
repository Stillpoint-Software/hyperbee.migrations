# Changelog

All notable changes to **Hyperbee.Migrations** are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Cassandra 4.2.1 / MySQL squash 4.2.3] — 2027-01-01 — Cassandra start-up and .NET 8 squash fixes

Applies to `Hyperbee.Migrations.Providers.Cassandra` and its `.Squash` package, which move to 4.2.1,
and `Hyperbee.Migrations.Providers.MySql.Squash`, which moves to 4.2.3.

### Fixed

- **The first Cassandra migration on a cluster of several nodes could fail with `Unknown CF`.** A node
  that did not know the new ledger table yet answered with a server error, and the provider stopped.
  It now waits up to 30 seconds, as it already did for the other errors of that moment.
- **A .NET 8 or .NET 9 project could not change a property of `CassandraTopologySignature` or
  `MySqlTopologySignature`**, for example in a `with` expression. The compiler reported CS7069.

## [4.3 / Postgres 5.2] — 2027-01-01 — Smaller provider packages

Applies to the Aerospike, Couchbase, MongoDB, OpenSearch, Postgres and SQLite providers and their
`.Squash` packages. The two Postgres packages move to 5.2, the others to 4.3.

### Changed

- **These six providers no longer depend on `Microsoft.CodeAnalysis.CSharp`**, about 10 MB that an
  application never used to run migrations. Only the squash command needs it, so it is now a
  dependency of the `.Squash` packages. The other four providers already worked this way.

### Breaking

- **The squash classes of these six providers moved to their `.Squash` packages**, for example
  `PgDumpSnapshotStrategy` and `PostgresTopologySignature`. Names and namespaces are the same. If you
  use one directly, reference the `.Squash` package and compile again.
- **Upgrade a provider and its `.Squash` package together.** An earlier `.Squash` package does not
  work with the new provider package, and NuGet does not prevent the combination. A project that only
  runs migrations needs no code change, unless its own code uses `Microsoft.CodeAnalysis` without
  referencing it.

### Fixed

- **The first Couchbase migration on a new cluster could fail with `empty vBucketMap [12003]`.** The
  provider took a bucket that has no nodes yet for a healthy one, so it created the ledger index too
  early. It now waits until the bucket has nodes.

## [4.2 / Postgres 5.1] — 2026-12-31 — Four new providers

Adds providers for SQL Server, MySQL and MariaDB, DynamoDB, and Cassandra and ScyllaDB, each
with its squash package, standalone runner and sample project. The Postgres provider now also
runs on CockroachDB and YugabyteDB.
Every package moves to 4.2, except `Hyperbee.Migrations.Providers.Postgres` and
`Hyperbee.Migrations.Providers.Postgres.Squash`, which move to 5.1. Patch numbers differ
between packages (ADR-0032).

### Added

- **`Hyperbee.Migrations.Providers.Cassandra`**, a provider for Apache Cassandra and ScyllaDB,
  built on `CassandraCSharpDriver`. `.cql` scripts and code migrations. The lock is a
  lightweight transaction with a time to live. Cassandra cannot undo a schema change, so a
  failed migration makes the next run stop with `MigrationInterruptedException` (ADR-0027).
  Targets `net11.0;net10.0;netstandard2.1`.
- **`Hyperbee.Migrations.Providers.Cassandra.Squash`**, which adds Cassandra and ScyllaDB to
  `hyperbee-migrations squash`. It builds and checks the squash in single-node containers.
- A standalone runner and a sample project for Cassandra.
- **`Hyperbee.Migrations.Providers.DynamoDB`**, a provider for Amazon DynamoDB, built on
  `AWSSDK.DynamoDBv2`. One table holds the ledger and the lock. `.pql` scripts create and change
  tables with the JSON parameters of the AWS API, and run PartiQL for items. DynamoDB cannot undo
  a table change, so a failed migration makes the next run stop with
  `MigrationInterruptedException` (ADR-0027). Targets `net11.0;net10.0;netstandard2.1`.
- **`Hyperbee.Migrations.Providers.DynamoDB.Squash`**, which adds DynamoDB to
  `hyperbee-migrations squash`. It builds and checks the squash in DynamoDB Local containers.
- A standalone runner and a sample project for DynamoDB.
- **`Hyperbee.Migrations.Providers.MySql`**, a provider for MySQL and MariaDB, built on
  `MySqlConnector`. It has a ledger table, a lock table with atomic takeover of expired locks, and
  `.sql` and `.pql` resources through `MySqlResourceRunner`. Both engines commit each DDL statement
  by itself, so a failed migration is not rolled back: the next run stops with
  `MigrationInterruptedException` (ADR-0027). Targets `net11.0;net10.0;netstandard2.1`.
- A standalone runner and a sample project for MySQL.
- **`Hyperbee.Migrations.Providers.MySql.Squash`**, which adds MySQL and MariaDB to
  `hyperbee-migrations squash`. The script is verified on an empty database before the CLI writes it.
- **`Hyperbee.Migrations.Providers.SqlServer`**, a provider for SQL Server and Azure SQL, built on
  `Microsoft.Data.SqlClient`. It has a ledger table, a lock table with atomic takeover of expired
  locks, `.sql` and `.pql` resources through `SqlServerResourceRunner` with `GO` batches, and
  transaction-scoped apply (ADR-0028). Targets `net11.0;net10.0;net8.0`.
- **`AddSqlServerConnection( connectionString )`**, which registers the `SqlServerConnectionFactory`
  that the runner opens connections from.
- A standalone runner and a sample project for SQL Server.
- **`Hyperbee.Migrations.Providers.SqlServer.Squash`**, which adds SQL Server and Azure SQL to
  `hyperbee-migrations squash`. The script is the schema difference that DacFx computes, and it is
  verified on an empty database before the CLI writes it.
- **CockroachDB and YugabyteDB support in `Hyperbee.Migrations.Providers.Postgres`.** On CockroachDB
  the provider used to fail while it created its ledger. Neither database reliably rolls back DDL,
  so there the runner marks a migration as in progress (ADR-0027) instead of running it in a
  transaction. The `squash` command works on both, in containers of the same database.
- **MongoDB resource files can run any database command** with `RUN COMMAND ON <db> { ... }`.
- **`CREATE BUCKET ... WITH { ... }`** sets `evictionPolicy`, `replicaIndex`, `durabilityMinLevel`,
  `conflictResolutionType`, `compressionMode`, `storageBackend` and `maxTTL` on Couchbase.
- **`CREATE PIPELINE` and `DROP PIPELINE`** manage ingest pipelines on OpenSearch.

### Breaking

- **A provider now implements one squash interface, `ISquashProvider`** (ADR-0033). These types in
  `Hyperbee.Migrations.Squash` are obsolete and hidden, because nothing outside a provider used them.
  They stay so that earlier provider packages still work:
  `ISquashStrategy`, `ISnapshotCanonicalizer`, `ISquashVerifier`, `IDataOpClassifier`,
  `ISquashGenerationContext`, `SquashStrategyDescriptor` and `NullSquashStrategy`.
- **`Add{Provider}Migrations` no longer registers squash classes.** Create them with `new` if you
  used them directly. They no longer have a `ProviderId`, and their methods take the provider's own
  context type.
- **Upgrade a provider and its `.Squash` package together.** An earlier `.Squash` package does not
  work with the new provider package. Earlier provider packages do work with `Hyperbee.Migrations`
  4.2, and a project that only runs migrations needs no code change.

### Changed

- **OpenSearch.Aws no longer sets its own `AWSSDK.Core` version.** It takes the one that
  `AWSSDK.SecurityToken` asks for, so the AWS packages line up (ADR-0034).
- **`LockMaxLifetime` no longer has an effect on Aerospike, Couchbase and OpenSearch**, and is
  marked obsolete there. It used to end the lock with the migration still running. The
  matching `Migrations:Lock:MaxLifetime` setting of the Aerospike and Couchbase runners is
  ignored. A hung migration now holds the lock until its process is stopped.
- `MigrationLockExpiredException` (OpenSearch) was never thrown and is marked obsolete.

### Fixed

- **`ToVersion` was ignored when the run had nothing to do at that version.** If that migration was
  already applied, a second `Up` run applied every later one. If it was already undone, a second
  `Down` run undid every earlier one. A version that no migration has was ignored too. The runner now
  never goes past `ToVersion`, and logs how many migrations it holds back. **Check your
  applications for an old `ToVersion` before you update:** one that still has it set may have been
  getting new migrations anyway, and now stops getting them.
- **A generated Postgres squash failed on a new database** with `schema "migration" already exists`,
  because it contained the migration ledger and every migration before the range. It now holds only
  what the range adds. Generate again any Postgres squash that you have not deployed yet.
- **The Postgres squash command now checks its result before it writes a file,** as ADR-0019 requires.
  It applies the squash to a new database and compares it with the original migrations.
- **A Postgres squash could change a function.** Lines in a function body that started with `SET`,
  `RESET` or a backslash were removed.
- **The Postgres fleet check read the table `migration.migrations`,** and the ledger is
  `migration.ledger`. The missing table counted as "nothing applied", so an environment in the middle
  of the range passed. Set `table-name` in the manifest only if you changed the ledger name.
- **The migration runner could not read a generated MongoDB squash.** The file held JSON sections that
  are not statements. It is now a `.pql` file of `RUN COMMAND` statements, which holds only what the
  range adds, in every database. The command checks it on a new server before it writes a file.
  Generate again any MongoDB squash that you have not deployed yet.
- **A MongoDB squash could change an index or a validator.** Index fields were sorted by name, and
  fields named `v`, `ns` or `uuid` were removed everywhere, also inside a validator.
- **The MongoDB fleet check read a collection that is not the default ledger.** Its default is now
  `ledger`.
- **The migration runner could not read a generated Couchbase squash,** for the same reason. It is now
  a `.pql` file with the statements for every bucket, scope, collection and index that the range adds,
  and the command checks it on a new cluster before it writes a file. Generate again any Couchbase
  squash that you have not deployed yet.
- **The Couchbase squash command could fail with "rebalance in progress"** for as long as it ran. It
  restarted the index service of its container at a moment when that service does not recover.
- **The Couchbase fleet check did not send credentials, read a collection that is not the default
  ledger, and took a query error for an empty ledger.** It now uses `username` and `password`, reads
  `migrations.ledger`, and fails when it cannot read an existing ledger.
- **A Couchbase script could not use a scope or collection right after creating it.** The runner now
  waits until the query service knows it. `CREATE SCOPE` and `CREATE COLLECTION` also skip what
  already exists, so an interrupted migration can run again.
- **`DROP BUCKET` on Couchbase never deleted a bucket that exists.** It now does, and waits until the
  bucket is gone. Check scripts that contain it before you run them on a new environment.
- **Couchbase seed documents for a collection outside the default scope went to the default scope.**
  `DocumentsFromAsync` with `bucket/scope/collection` now writes to that scope. A migration that has
  already run does not run again, so move documents that it put in the wrong place.
- **The Couchbase runner took the lock with `Migrations:Lock:Enabled` set to `false`,** and then
  stopped because it had no lock name. It now runs without a lock.
- **`RequireUnsafeJustification` on OpenSearch had no effect.** `UNSAFE` and `NO WAIT` always needed a
  reason. They now need one only when the option is on, which `WithProductionDefaults()` does.
- **OpenSearch scripts failed in an application with several providers** with `Multiple migration
  providers ... are registered`. `OpenSearchResourceRunner` now works beside other providers.
- **`CREATE INDEX` on Couchbase was skipped when another collection in the bucket had an index with
  the same name.**
- **The migration runner could not read a generated OpenSearch squash,** for the same reason. It is now
  a `.pql` file with the statements for every pipeline, index, alias, template and ISM policy that the
  range adds, and the command checks it on a new cluster before it writes a file. Generate again any
  OpenSearch squash that you have not deployed yet.
- **An OpenSearch squash could lose a mapping or a setting.** Fields named `version`, `uuid` or
  `creation_date` were removed everywhere, also inside a mapping.
- **The OpenSearch fleet check read an index that is not the default ledger.** Its default is now
  `.migrations`.
- **OpenSearch script files did not wait for new indices** when `WaitMode` is `PerMigration`.
- **The migration runner could not read a generated Aerospike squash,** for the same reason. It is now
  a `.pql` file of `CREATE INDEX` statements for every namespace, which holds only what the range adds,
  and the command checks it on a new cluster before it writes a file. Generate again any Aerospike
  squash that you have not deployed yet.
- **The Aerospike fleet check never found an applied migration,** so every environment looked empty. It
  now reads the version from the ledger record, and fails when the ledger's namespace does not exist.
- **The .NET 10 squash command failed with `MissingMethodException`** when the migration project loaded
  a newer `System.Text.Encodings.Web` than the tool, for example through console logging.

- **An app did not start after the originals of a squash were deleted.** The runner threw
  `MigrationLoadException` for every replaced version that had no class. `Replaces` now takes the
  versions as written, and the runner finds the deleted ones in the ledger. A custom
  `IMigrationRecordStore` must implement `ReadRecordIdsAsync`, and a custom `IMigrationConventions`
  must implement `GetVersion`, before the originals are deleted. Both throw until then.
- **`ReplacesRange` failed when the versions in the range had gaps.** A range now stands for the
  migrations in the assembly between its ends. To delete the originals, list them in `Replaces`.
- **Aerospike: `YamlDotNet` is now at least 18.1.2**, which fixes a high-severity vulnerability
  ([GHSA-r5w3-c3gf-w53h](https://github.com/advisories/GHSA-r5w3-c3gf-w53h)). `Aerospike.Client`
  brings it in.
- **Aerospike: a runner that lost its lock could renew and delete the lock of the runner that
  replaced it.** The lock record now names its owner, and a lost lock is logged as critical.
- **A second runner could start while a long migration was still running.** Every provider let
  go of the lock after `LockMaxLifetime` (1 hour by default). All six now renew the lock until
  the migrations finish, however long that takes. On MongoDB, Postgres and SQLite,
  `LockMaxLifetime` is now how long the lock of a dead runner blocks the next one.
- **PostgreSQL: runners that started together on a new database could crash** with
  `duplicate key value violates unique constraint "pg_namespace_nspname_index"` or a similar error,
  because all of them create the ledger tables before any can hold the lock. The provider now
  retries.
- **A `StartMethod` or `StopMethod` name that matches no usable method made the runner repeat
  without end.** With a wrong start method the migration never ran. With a wrong stop method it
  ran again on every pass. `[Migration( 1000, "development" )]` triggered this, because it sets a
  start method and not a profile. `MigrationRunner` now throws `MigrationLoadException` before it
  runs any migration. Applied migrations, and migrations that never use the names (cron, squash,
  and `IContinuousMigration`), are not affected.
- **Cancellation now ends a migration that keeps waiting** for its start or stop method.
- An overload with parameters no longer hides the start or stop method without parameters.

## [4.1.2 / MongoDB 4.1.3 / Postgres 5.0.4 / SQLite 4.1.0] — 2026-12-24 — SQLite provider

Adds a sixth provider, with the same parts as the other five: provider package, squash
package, standalone runner and sample project. Every other package also takes a new patch
version, because this change edits `Directory.Packages.props` and each package's version
filter includes it (ADR-0032).
The two SQLite packages ship as 4.1.0. Every 4.1 package moves to 4.1.2.
`Hyperbee.Migrations.Providers.Postgres` moves to 5.0.4 and
`Hyperbee.Migrations.Providers.Postgres.Squash` to 5.0.2, and
`Hyperbee.Migrations.Providers.MongoDB` moves to 4.1.3, because the lock fixes
below touch only those providers.

### Added

- **`Hyperbee.Migrations.Providers.Sqlite`**, built on `Microsoft.Data.Sqlite`. Ledger
  table, lock table with atomic expired-lock takeover, raw `.sql` and `.pql` resources via
  `SqliteResourceRunner`, and transaction-scoped apply (ADR-0028) over a single
  connection. Targets `net11.0;net10.0;netstandard2.1`, so net8.0 and net9.0 consumers
  resolve the netstandard asset.
- **`AddSqliteConnection( connectionString )`**, which registers the
  `SqliteConnectionFactory` the runner opens connections from. `Microsoft.Data.Sqlite`
  ships no data-source type and no DI extension, so unlike the other five providers there
  is no consumer-registered client to pick up; subclass `SqliteConnectionFactory` to apply
  connection-scoped pragmas.

- **Tests of full SQLite runs**, through the public registration and the typed runner, on
  every framework, and a Postgres + SQLite host in the gating integration tier. ADR-0031
  now describes tests against an embedded engine.

- **`Hyperbee.Migrations.Providers.Sqlite.Squash`**, which gives `hyperbee-migrations squash`
  a `sqlite` provider. It needs no Docker: it builds and verifies each squash in temp-file
  databases. The body is the difference the range makes, so a range that starts after your
  first migration works; a range that alters a table created before it is refused.
- **`Hyperbee.MigrationRunner.Sqlite`**, a standalone runner with a Dockerfile. It exits with
  code 1 when a migration fails.
- **`Hyperbee.Migrations.Sqlite.Samples`**, a sample migration project. Unit tests on every
  pull request apply it with the standalone runner and squash it with the CLI.

### Fixed

- **`hyperbee-migrations` could not load a provider's native library** from a migration
  project's build output. The CLI now finds native libraries through the project's
  `.deps.json`, as it already did for managed packages (ADR-0024).

- **`Hyperbee.Migrations.Providers.Postgres`: an expired migration lock is taken over.** The
  expiry check compared the lock's `timestamp` column as a `DateTimeOffset`, which never
  matched, so a crashed runner's lock blocked every later run until its row was deleted by
  hand. Acquisition is now one `INSERT ... ON CONFLICT DO UPDATE` statement guarded on the
  stored expiry, so only one of several overlapping runners can take over. **A run that
  outlasts `LockMaxLifetime` (default 1 hour) can now overlap with the next run;** raise the
  setting if your migrations take longer.
- **`Hyperbee.Migrations.Providers.Postgres`: releasing a lock removes only that runner's
  lock.** It previously deleted whichever row was present. The lock table's schema is
  unchanged.
- **`Hyperbee.Migrations.Providers.Postgres`: a fractional `LockMaxLifetime` works in every
  locale.** Where the decimal separator is a comma, it produced `invalid input syntax for
  type interval`, reported as `MigrationLockUnavailableException`.
- **`Hyperbee.Migrations.Providers.Postgres`: taking over an expired lock logs a warning**
  with the time the lock expired.

- **`Hyperbee.Migrations.Providers.MongoDB`: releasing a lock removes only that runner's
  lock.** It previously deleted whichever lock document was present, so a runner that
  overran `LockMaxLifetime` (default 1 hour) and lost the lock to a successor freed the
  successor's lock when it finished, letting a third runner migrate alongside it. The
  delete now filters on the `LockedOn` stamp of the acquisition that holds the document.
  The document's shape is unchanged, so an existing deployment needs no migration.
- **`Hyperbee.Migrations.Providers.MongoDB`: acquiring the lock is one statement.** It read
  the document, checked expiry, deleted it and inserted a replacement as four separate
  operations. Acquisition is now a single conditional upsert guarded on the stored expiry.
- **`Hyperbee.Migrations.Providers.MongoDB`: an unreachable server reports
  `MigrationLockUnavailableException`.** The read that opened acquisition sat outside the
  error handler, so a connectivity failure escaped as the driver's own `TimeoutException`
  while the same failure during the insert was wrapped.

- **`Hyperbee.Migrations.Providers.Postgres`: a resource timeout longer than a minute
  is honoured.** `PostgresResourceRunner` set `CommandTimeout` from the `TimeSpan`'s
  seconds component rather than its total, so a 5-minute timeout reached Npgsql as 0,
  which it reads as no timeout at all, and a 90-second timeout reached it as 30. A
  timeout under a second now rounds up to 1 instead of truncating to no limit.

### Notes

- **There is no `SchemaName` option.** SQLite has no schemas; the database file named by
  the connection string is the namespace. Set `TableName`, `LockName` and `ReplacesName`
  when the ledger shares a file with application tables.
- **`Replaces` is a child table, not a column.** SQLite has no array type, so the
  `bigint[]` the Postgres ledger uses is normalized into
  `migration_ledger_replaces (record_id, version)`, indexed on `version`.
- **The lock row carries an `owner` token, and takeover is one statement.** Acquisition is
  `INSERT ... ON CONFLICT (id) DO UPDATE ... WHERE release_on < @now`, so two runners that
  both see an expired lock cannot both take it over; release is
  `DELETE ... WHERE id = 1 AND owner = @owner`, so a runner that outlived its own lock
  cannot remove its successor's row. Release also opens its connection through
  `SqliteConnectionFactory.OpenConnectionAsync`, so a subclass's connection-scoped pragmas
  apply to it.

## [4.1.1 / Postgres 5.0.1] — 2026-12-19 — Dependency patches

Every package moves to a new patch version: 4.1.1, and 5.0.1 for the two Postgres
packages, because each package's version filter includes `Directory.Packages.props`
(ADR-0032). No API changes.

### Changed

- **MongoDB.Driver and MongoDB.Bson 3.14.1 → 3.14.2**, used by the MongoDB providers.
- **AWSSDK.Core 4.1.100 → 4.1.100.2 and AWSSDK.SecurityToken 4.1.100 → 4.1.100.1**, used by
  `Hyperbee.Migrations.Providers.OpenSearch.Aws`.
- **FluentAssertions 8.11.0 → 8.12.0**, in the tests only; no package ships it.

## [Postgres 5.0.0] — 2026-12-18 — Npgsql 11

Applies to `Hyperbee.Migrations.Providers.Postgres` and
`Hyperbee.Migrations.Providers.Postgres.Squash`, which move to 5.0.0. Every other package
stays on 4.1.0. This is a major release because Npgsql types such as `NpgsqlDataSource` are
part of the Postgres provider's public API.

### Changed

- **Npgsql 11.0.0 on net10.0 and net11.0.** The net8.0 build, which net8.0 and net9.0
  applications use, stays on Npgsql 10.0.4, because Npgsql 11 ships no net8.0 asset.
- **No `Npgsql.DependencyInjection` dependency on net10.0 and net11.0.** Npgsql 11 includes
  `AddNpgsqlDataSource` itself. The net8.0 build still depends on
  `Npgsql.DependencyInjection` 10.0.4.

### Who needs to change code

- **Apps on net10.0 or net11.0 that reference `Npgsql.DependencyInjection` directly:**
  remove that reference. With it and Npgsql 11 both present, `AddNpgsqlDataSource` is
  ambiguous (CS0121).
- **Apps on net10.0 or net11.0 that pin Npgsql 10.x:** move to Npgsql 11. Otherwise NuGet
  reports a package downgrade (NU1605).
- **Code that calls Npgsql directly:** check Npgsql 11's breaking changes in its release notes.
- **Apps on net8.0 or net9.0:** no change.

## [4.1.0] — 2026-12-17 — Dependency refresh, net11.0 + netstandard2.1

**From 4.1.0, each package has its own version** ([ADR-0032](docs/decisions/0032-per-package-versioning.md)).
Every package starts at 4.1.0. From here a release publishes only the packages that changed,
so a Postgres fix ships a new `Hyperbee.Migrations.Providers.Postgres` and nothing else.
Mixing versions is expected: each provider's package declares the lowest
`Hyperbee.Migrations` it needs. Entries after 4.1.0 name the packages they apply to.

Every package dependency is on its latest version
([#133](https://github.com/Stillpoint-Software/hyperbee.migrations/issues/133)) except
Npgsql, which stays on 10.x; Npgsql 11 comes in a Postgres-only major release. The packages
now target net11.0 and net10.0, and net8.0 and net9.0 applications keep working through a
downlevel build. For almost every application this is a drop-in update: no code changes.

### Why

net8.0 and net9.0 reached end of support on 2026-11-10, and the 11.x lines of
Microsoft.Extensions and Serilog no longer ship assets for them. The libraries now target
the current runtimes and keep net8.0 and net9.0 applications working through a downlevel
build, the pattern the other Hyperbee packages use.

### Changed

- **Target frameworks.** Libraries target `net11.0;net10.0;netstandard2.1`. A net8.0 or
  net9.0 application resolves the netstandard2.1 build. The Aerospike, Couchbase and
  Postgres providers (and their Squash packages) target `net11.0;net10.0;net8.0` instead,
  because Aerospike.Client 8.6, Couchbase.Extensions.Locks 5 and Npgsql publish no
  netstandard build. Executables (runners, CLI) target `net11.0;net10.0`.
- **Roslyn.** No package depends on `Microsoft.CodeAnalysis.CSharp.Scripting` any more: no
  code used the scripting API. The five providers that parse migration source for squash
  depend on `Microsoft.CodeAnalysis.CSharp` 5.13.0; the core depends on no Roslyn package.
  An application that used the scripting API only through this transitive reference must
  now reference it directly.

### Who needs to change code

Only an application that implements its own `IMigrationRecordStore`, runs on net8.0 or
net9.0, and overrides `IntersectWithAppliedAsync` or `IntersectWithSquashedAsync`. On those
frameworks the two methods now return `IReadOnlyCollection<T>`, because the netstandard2.1
build they resolve has no `IReadOnlySet<T>`. Change the return type, and keep returning a
`HashSet<T>`. On net10.0 and net11.0 both methods still return `IReadOnlySet<T>`, and both
have default implementations, so a record store that does not override them is unaffected
on every framework.

### Fixed

- **Couchbase REST calls with `WithPasswordAuthentication`.** The REST handler read only the
  deprecated `ClusterOptions.UserName` / `Password`, so a host configured with the current
  API sent no usable credentials. The handler now uses the configured authenticator and
  falls back to the deprecated properties.
- **Vulnerable transitive packages.** `System.Text.Json` 10.0.2 (GHSA-jhxf-6qff-p2jg, High),
  `SSH.NET` 2025.1.0 (GHSA-q939-rpr3-3284, High) and `Microsoft.Build.Tasks.Git` 10.0.102
  (GHSA-23fw-v26w-5gfq, Moderate) are gone. The Snappier and SharpCompress pins, and the
  transitive pinning that applied them, are removed: MongoDB.Driver 3.14.1 and
  CouchbaseNetClient 3.10.2 already depend on fixed versions.

### Dependencies

- Microsoft.Extensions.* 10.0.2 → 11.0.1 (downlevel builds pin 10.0.16, the newest line that
  declares net8.0 / net9.0 support); Serilog.Extensions.Hosting / Settings.Configuration → 11.0.1.
- Npgsql 10.0.1 → 10.0.4 (11.x deferred, see above); MongoDB.Driver 3.6.0 → 3.14.1; CouchbaseNetClient 3.8.1 → 3.10.2;
  Couchbase.Extensions.Locks 2.1.0 → 5.0.1; Aerospike.Client 8.2.0 → 8.6.0;
  AWSSDK.Core / SecurityToken → 4.1.100.
- Parlot 1.5.7 → 2.5.1 (internal: `ZeroOrOne` now returns a list, so the parsers use an
  `Else(default)` helper that keeps the 1.x behavior); YamlDotNet 16.3.0 → 18.1.1;
  Cronos 0.11.1 → 0.13.0.
- Test and build tooling (MSTest, Testcontainers, NSubstitute, coverlet, SourceLink and
  others) to latest. New: PolySharp (build-time only), `Microsoft.Bcl.TimeProvider` and
  `System.Runtime.Loader` on netstandard2.1.

## [4.0.0] — 2026-12-10 — OpenSearch client 2.x / AWS SDK v4

**Major release. It only affects OpenSearch users.** The OpenSearch provider moves from the
OpenSearch .NET client 1.8.0 to 2.4.0. The AWS extension moves from AWS SDK v3 to v4
and now ships `AWSSDK.SecurityToken`. No other provider changed, but per the lockstep
versioning policy every package takes the new major.

### Why

`Hyperbee.Migrations.Providers.OpenSearch.Aws` 3.x depended on
`OpenSearch.Net.Auth.AwsSigV4` 1.8.0, which is built against AWS SDK v3 and asks only for
"AWSSDK.Core 3.7.400.11 or later". In any app that also uses AWS SDK v4 (the current
SDK), NuGet resolves AWSSDK.Core 4.x. The v3-built signer then runs on a v4 Core it was never
compiled for, and on AWSSDK.Core 4.1 **every SigV4-signed OpenSearch request fails**.
The only workaround was to pin AWSSDK.Core back to 4.0 and suppress the NU1605 downgrade
warning.

Separately, the default credential chain resolves IRSA / web-identity and assume-role
credentials through AWS STS, which the SDK loads from the `AWSSDK.SecurityToken`
assembly by reflection at runtime. 3.x did not reference it. Unless the app happened to,
IRSA failed at runtime even though the docs said it was supported.

### Changed (breaking)

- **OpenSearch.Client / OpenSearch.Net / OpenSearch.Net.Auth.AwsSigV4: 1.8.0 → 2.4.0.**
  `ConnectionSettings` and `IOpenSearchClient` appear in the provider's public API (the
  `configureSettings` hook from 3.2.0, and the registered client), so code compiled
  against 3.x must be recompiled against the 2.x client. Source changes are small; the one
  this repo hit is the enum rename `OpenSearch.Net.WaitForStatus` → `OpenSearch.Net.HealthStatus`.
- **AWS extension: AWS SDK v3 → v4.** `OpenSearchAwsAuthenticationOptions.Credentials` is
  now an AWS SDK v4 `AWSCredentials`. Minimums: `AWSSDK.Core` 4.1.1.2 (the signer's floor)
  and `AWSSDK.SecurityToken` 4.1.1.
- **Default credential chain** now uses `DefaultAWSCredentialsIdentityResolver` (SDK v4)
  instead of the obsolete `FallbackCredentialsFactory`. The chain's behavior and
  per-request credential refresh are unchanged.

### Fixed

- **OpenSearch on AWS fails every request when the app uses AWSSDK.Core 4.1.** Fixed by the
  signer upgrade above.
- **IRSA / web-identity / assume-role credentials fail at runtime with "AWSSDK.SecurityToken
  could not be found".** The AWS extension now references `AWSSDK.SecurityToken`.

### Upgrading from 3.x

- If you added workaround pins for `AWSSDK.Core` 4.0.x and/or `AWSSDK.SecurityToken`
  (typically with `NoWarn="NU1605"`), **remove them**. A pin below 4.1.1.2 now conflicts
  with this package's minimum, and `AWSSDK.SecurityToken` is supplied for you.
- If you call `configureSettings` or use `IOpenSearchClient` directly, recompile against
  OpenSearch.Client 2.x and fix any renamed types.
- Non-OpenSearch users: bump the version; no code changes.

## [3.2.0] — 2026-08-26 — Ledger Wire Contract (repairs 3.0.0 / 3.1.0)

**Upgrade if you use OpenSearch or MongoDB.** Two defects shipped in 3.0.0 and persisted
through 3.1.0, both from the same root cause: the ledger's identity on the wire — which
index a document lives in, what its fields are named — was allowed to depend on
configuration the library does not own.

- **OpenSearch was broken outright.** Every migration run that discovered at least one
  migration failed before contacting the cluster, including through the shipped runner and
  CLI. Not AWS-specific.
- **MongoDB failed silently.** Squash reconciliation matched nothing, so squashed
  migrations re-ran on every invocation with no error to notice.

Both are fixed with no consumer action and no data migration. Couchbase carried a latent
form of the same coupling and is now pinned. The release also adds a `ConnectionSettings`
escape hatch on the OpenSearch client factories, which is purely additive — source- and
binary-compatible with 3.1.x.

### Added

- **OpenSearch: `configureSettings` escape hatch on both client factories.**
  `AddOpenSearchClient` and `AddOpenSearchAwsClient` (and both `IConfiguration` overloads)
  gain an `Action<ConnectionSettings>` parameter, applied **last** — after the endpoint
  and authentication wiring — so a consumer can override anything the library set.

  **Purely additive: source- and binary-compatible with 3.1.x.** This ships as four new
  overloads rather than as an appended optional parameter. Appending one would have been
  source-compatible but not binary-compatible: it changes the existing method's signature,
  so the 3.1.x entry point stops existing and any assembly compiled against it throws
  `MissingMethodException` until recompiled. A minor release must not do that. The four
  3.1.x signatures are preserved exactly and forward to the new ones, and a reflection
  test pins all eight so the guarantee cannot regress silently.

  OpenSearch is the only provider whose client the library constructs; the other four
  resolve a consumer-registered client and already have full control. Until now the only
  way to reach `ConnectionSettings` — for `RequestTimeout`, `MaximumRetries`,
  `EnableHttpCompression`, a proxy, `ServerCertificateValidationCallback` on a
  self-signed development cluster, `DisableDirectStreaming` while debugging, or a
  `DefaultMappingFor` over your *own* document types — was to stop calling the factory
  and hand-roll the registration, forking the auth-mode switch, the AWS-endpoint
  loud-fail, and the mutual-exclusion guard along with it.

  Because the hook makes it reachable, registration now validates one ledger property
  through the configured inferrer and fails with a pointed message if field-name
  inference is no longer camelCase — the ledger index carries a `strict` camelCase
  mapping that such a change would otherwise break at first write with an opaque
  `strict_dynamic_mapping_exception`. Validation runs only when a hook is supplied.

  This is *not* the remedy for the OpenSearch `_mget` defect below; see ADR-0029.

### Fixed

- **OpenSearch: every migration run failed on a stock client (regression, v3.0.0–v3.1.0).**
  `IntersectWithAppliedAsync` issues one `_mget`, which carries an index in the URL *and*
  in each body entry. The URL index was set explicitly from
  `OpenSearchMigrationOptions.LedgerIndex`, but the body entries were left to resolve via
  `IndexName.From<OpenSearchMigrationRecord>()` — CLR-type inference that reads
  `ConnectionSettings.DefaultMappingFor<T>()` / `DefaultIndex()`. Neither
  `AddOpenSearchClient` nor `AddOpenSearchAwsClient` configures either, so request
  serialization threw `Index name is null for the given type and no default index is set`
  **before any byte reached the wire**. `MigrationRunner.RunAsync` calls
  `IntersectWithAppliedAsync` unconditionally whenever at least one migration is
  discovered, so this broke every OpenSearch run — including through the library's own
  `Hyperbee.MigrationRunner.OpenSearch` and the CLI. The `_mget` now sets the ledger index
  per operation. No API change; no consumer action required. Consumers who worked around
  this by declaring their own `DefaultMappingFor<OpenSearchMigrationRecord>` or by forking
  a client factory can remove both.

  Affects `Hyperbee.Migrations.Providers.OpenSearch` and
  `Hyperbee.Migrations.Providers.OpenSearch.Aws` 3.0.0 and 3.1.0. Not AWS-specific.

- **MongoDB: squash reconciliation silently covered nothing (regression, v3.0.0–v3.1.0).**
  `IntersectWithSquashedAsync` built its filter half typed and half literal — a typed
  expression for `Kind` (which renders through the BSON class map, producing `Kind`) and
  a raw string for `"replaces"` (which renders verbatim). The driver's default element
  name is the member name, so the writer stores `Replaces`; the rendered filter
  `{ "Kind": 1, "replaces": { "$in": [...] } }` could never match. The method returned an
  empty set for every input, so a squash was never recognized as covering its replaced
  versions and **those migrations re-ran**. The failure was silent because an empty set
  is also the correct answer whenever nothing is squashed. Both terms are now typed.

  No wire change: the fix corrects the query to match what the writer already produces.
  Deliberately *not* fixed by pinning element names with `[BsonElement]` or a registered
  class map — pinning would orphan any deployment whose consumer registered a global
  naming convention.

- **Couchbase: ledger documents now serialize through a pinned serializer.**
  `IntersectWithSquashedAsync` must name ledger fields as text (`m.kind`, `m.replaces`)
  because N1QL has no typed field reference, but ledger documents serialized through
  `ClusterOptions.Serializer` — consumer-owned configuration. A consumer registering a
  System.Text.Json serializer, or a Newtonsoft one without the camelCase resolver, wrote
  `Kind`/`Replaces` and the squash query silently matched nothing, with the same
  re-run consequence as the MongoDB defect above. Ledger KV reads and writes now use a
  library-owned `DefaultSerializer` in its default configuration.

  **Behavior note:** this is byte-for-byte identical for consumers on the stock Couchbase
  serializer, which is the default. Consumers who set a *custom* `ClusterOptions.Serializer`
  will see new ledger rows written in the canonical camelCase shape. Existing rows stay
  readable by key (`ExistsAsync`, `IntersectWithAppliedAsync` are key-based and unaffected);
  `ReadAsync` on a row written under a custom shape may return null `RunOn`/`Checksum`,
  which can cause one extra cron evaluation. Squash reconciliation, which was broken for
  this configuration, starts working.

### CI

- **Integration tests gate PRs again.** Since `7ff3808` (twelve days before 3.1.0) the
  repository has had **zero integration coverage in CI**, and no working way to restore
  it. Tagging every container-spinning class `[TestCategory("LocalOnly")]` left the CI
  job's negative filter (`TestCategory!=LocalOnly`) matching nothing; `dotnet test` fails
  on a no-match, so the whole job was gated behind repo variable
  `RUN_HEAVY_INTEGRATION` — which was never created, and whose documented "re-enable with
  no code change" path provably does not work (the filter still excludes `LocalOnly`, so
  flipping the variable un-skips a matrix that matches zero tests and fails). Both defects
  fixed in this release shipped through that gap.

  Every integration class was then measured against explicit criteria rather than
  assumed heavy. **Every integration test in the repository now runs automatically:**

  - **115 tests on every PR** (~2 min) — a `Gating` tier selected **positively** on
    `TestCategory=Gating`, across OpenSearch (88), MongoDB (10), Postgres (9),
    Aerospike (6) and multi-provider (2). No Docker image builds in the PR path, so
    the MCR/Azure-Front-Door pull-throttle failure class is removed there rather than
    mitigated. A guard step fails the build by name if a cell matches zero tests, so
    the trap cannot silently recur.
  - **12 tests on manual dispatch** — the `LocalOnly` remainder: the provider runner
    suites plus `CliBinaryEndToEndTests` (Docker image builds) and 3 Couchbase squash
    classes. A further 6 multi-node tests stay on their existing manual workflow.
  - **3 tests quarantined as `[TestCategory("Flaky")]`.** The
    `Should_Fail_WhenMigrationHasLock` test in the Aerospike, MongoDB and Couchbase
    runner suites asserts on a race — it starts concurrent runner containers and
    requires one to observe lock contention, which does not happen on a fast host.
    Aerospike and MongoDB were measured failing with no defect present; the Postgres
    equivalent had already been commented out by an earlier author for the same reason.
    Excluded from automation so the post-merge signal stays trustworthy, and recorded
    as debt rather than quietly disabled.

    All 136 integration tests are accounted for; none are orphaned. Couchbase is the only exclusion on speed: its six
    tests pass but take 5–6.5 minutes, five to six times every other cell combined,
    because `IsolatedCouchbaseContainer` waits out the GSI indexer's initial rebalance.

  `RUN_HEAVY_INTEGRATION` is removed, replaced by a **Heavy Integration Tests** workflow
  that runs on demand for any provider and framework — a trigger that, unlike the repo
  variable, actually works. A push-to-`main` trigger was built and then removed before
  shipping: measuring the suite first showed it is not dependably green (an intermittent
  Aerospike runner test, plus the quarantined race above), and automating an unreliable
  suite produces a signal people learn to ignore. Enabling it is three commented lines
  once those are fixed; tracked in ADR-0031.

### Decisions

- [ADR-0029](docs/decisions/0029-ledger-wire-contract-is-library-owned.md) — the ledger's
  wire contract is library-owned, never inherited from consumer-configured client
  inference. Rule 1: ledger requests carry their target explicitly. Rule 2: every
  reference to a ledger field routes through the same serialization path as the writer.
  Rule 3: a wire-test tier between mock-tier and container-tier.
- [ADR-0030](docs/decisions/0030-connection-settings-escape-hatch.md) — `ConnectionSettings`
  escape hatch on the OpenSearch client factories
- [ADR-0031](docs/decisions/0031-test-tiers-and-ci-gating.md) — three test tiers
  (unit / wire / integration), positive CI selection on `TestCategory=Gating`, and the
  `LocalOnly` split; amends ADR-0010

### Tests

- New wire-shape test tier for the OpenSearch record store
  (`OpenSearchLedgerWireTests`): the real client and real serializer over an
  `InMemoryConnection`, so request construction and serialization actually execute with
  only the socket faked. This is the tier that was missing — the existing provider unit
  tests substitute `IOpenSearchClient` (a substitute never serializes) and the
  container-backed tests are compile-gated and excluded from CI. Includes a generalized
  probe asserting that *no* ledger operation depends on type→index inference, which
  guards the next regression rather than only this one.
- Two OpenSearch record-store integration tests for `IntersectWithAppliedAsync`, one of
  which drives the client produced by `services.AddOpenSearchClient(...)` — previously
  nothing exercised the shipped registration path end-to-end.
- `MongoDBLedgerWireTests` and `CouchbaseLedgerWireTests` — render the real queries the
  record stores issue and compare them against the real serializer output, with no mock
  and no container. The MongoDB assertions are convention-*independent* on purpose: they
  assert that the field a query asks for is the field the writer wrote, not that a field
  has a particular casing, so they still pass for a consumer who registered a camelCase
  convention. Pinning a literal casing would have made the tests agree with the bug.
- `MongoDBRecordStoreIntegrationTests` — squash and applied reconciliation against a real
  MongoDB. `IntersectWithSquashedAsync` previously had no coverage at any tier.
- `OpenSearchConnectionSettingsHookTests` — the hook reaches the resolved client on both
  registration paths, runs after auth wiring (a consumer override wins), stays optional,
  and loud-fails on a ledger-breaking field-name inferrer. Includes an ADR-0029
  cross-check that a consumer `DefaultIndex` does not become the ledger's index.

## [3.1.0] — 2026-05-29 — Interruption-Safe Ledger (crash / SIGTERM safety)

A migration interrupted mid-run — a SIGTERM from an orchestrator (Argo Rollouts
pre-init, a Kubernetes Job timeout), a SIGKILL after the grace period, or node
death — is now safe to restart. Previously the ledger row was written only after
the migration body completed, so an interruption left no record and the next run
re-ran the whole migration, double-applying non-idempotent data operations. v3.1
adds a two-tier safety model. Backward compatible: existing migrations and custom
`IMigrationRecordStore` implementations keep working unchanged.

### Highlights

- **Tier 1 — in-flight sentinel (all providers, fail-closed).** The runner writes a
  durable `Kind=InProgress` sentinel row before a migration body and deletes it after
  the journal write. On restart, a leftover sentinel means the migration was
  interrupted: `[DataMigration]` and unannotated migrations **fail closed**
  (`MigrationInterruptedException`) until an operator sets `ForceResume`;
  `[StructuralOnly]` migrations reap the sentinel and re-run (idempotent replay); cron
  and non-journaled migrations are exempt. Mirrors Flyway's failed-state /
  golang-migrate's dirty-flag discipline.
- **Tier 2 — transaction-scoped apply (Postgres, fail-clean).** Where the engine can
  wrap a migration's body and its journal write in one transaction, an interruption
  rolls back both atomically — no partial data, no ledger row, no sentinel, no operator
  step. Shipped for **Postgres** (a shared `NpgsqlConnection`/transaction enrolled by
  both the resource runner and the record store). The capability seam lets any provider
  opt in.
- **Per-provider tiers.** Postgres = Tier 2 (fail-clean). MongoDB, Couchbase, Aerospike,
  OpenSearch = Tier 1 (fail-closed) — for three of them that is the only engine-correct
  option (no transaction can wrap DDL-heavy migrations); the MongoDB seam is ready for a
  future replica-set opt-in. Tier 1 is the universal net for every provider.
- **Postgres ledger constraint widened.** The `kind` CHECK constraint now accepts
  `Recovery (3)` and `InProgress (4)`, with an idempotent in-place upgrade for existing
  deployments.
- **MongoDB `CreateCollection` is now idempotent** (guard-on-exists), matching the
  Couchbase/Aerospike create style, so a structural replay is a no-op.

### New public surface

- `MigrationRecordKind.InProgress`, `InProgressRecord`, `MigrationInterruptedException`
- `MigrationOptions.ForceResume` (promoted from the OpenSearch provider options)
- `ITransactionalRecordStore`, `IMigrationTransactionScope`, `MigrationContext.AmbientTransaction`

### Decisions

- [ADR-0027](docs/decisions/0027-interruption-safe-ledger.md) — Tier-1 marker-before-work
- [ADR-0028](docs/decisions/0028-transaction-scoped-apply.md) — Tier-2 transaction-scoped apply

### Tests

428 core + 889 squash unit tests (per target framework); 7 Postgres integration tests
including atomic body+journal rollback/commit and interrupt → fail-clean restart.

## [3.0.0] — 2026-05-12 — Migration Squashing (all 5 providers)

This release ships the destructive-model migration squash feature plus
the universal script-format resource form and the CLI extensibility
contract that lets each provider plug into `hyperbee-migrations squash`.
v3.0 is a major release because of two breaking changes around
`IMigrationRecordStore` and provider record-store schemas — both protected by
safe back-compat paths so existing v2 migrations and consumers keep working
unchanged.

The full release-readiness audit is closed: 5 release-blockers + 17
Redesigns + the F-tier deferred items are resolved.
Library tier ships at 1335 unit tests per target framework (.NET 8, 9, 10);
the five Squash provider packages
(`Hyperbee.Migrations.Providers.{Provider}.Squash`) ship as separate
NuGet packages so production deployments do not pay the Testcontainers /
Docker runtime cost.

### Highlights

- **Squash migrations** — declare a migration that subsumes a contiguous range
  of prior versions via `[Migration(version, Replaces = new[] { ... })]` or
  `[Migration(version, ReplacesRange = "1000-1500")]`. The runner reconciles
  per environment: mature environments auto-mark the squash without running
  its body; fresh environments run the squash as a baseline.
- **Squash codegen for all five providers** — every provider ships its
  own snapshot strategy in v1: Postgres `PgDumpSnapshotStrategy` (canonical
  `.sql` from `pg_dump --schema-only`), Aerospike `InfoSnapshotStrategy`,
  OpenSearch `RestStateDiffStrategy`, MongoDB `IntrospectionSnapshotStrategy`,
  Couchbase `HybridStrategy`. Shipping all five together is deliberate:
  the strategy abstraction is only proven correct by being implemented
  against the full provider matrix. **Outcome:** the 5-interface contract
  held for all five providers without modification.
- **Universal `.pql` script form** — the recommended shape for resource
  migrations. All four NoSQL providers accept multi-statement `.pql`
  (*Provider Query Language*) files with `--`/`//`/`/* */` comments and
  `;` terminators; Postgres accepts its native `.sql` and `.pql`. The
  legacy `.statements.json` JSON-array form continues to apply unchanged
  (backward-compatible, not recommended for new work).
- **Reversible migrations via `.down.pql`** (OpenSearch) — pair a
  `<name>.pql` Up script with a sibling `<name>.down.pql` Down script;
  the down script is dispatched in written order (author-owned teardown),
  preserving the R-19 partial-rollback ledger semantics. The legacy
  per-entry `rollback` field in `.statements.json` (auto-reverse) remains
  supported. Missing `.down.pql` ⇒ loud `RollbackNotSupportedException`
  before any mutation. Squashes are up-only, so generated squashes carry
  no down script.
- **Fleet readiness gate** — the squash CLI refuses generation while any
  registered fleet member is mid-range (`MidRangeFleetException`), and the
  runner refuses a mid-range environment loudly at apply time
  (`MidRangeSquashException`, with a `recover from-mid-range` escape hatch).
  A deploy-time fleet-staleness gate was specified during design but cut
  as redundant before ship (the apply-time refusal already makes the
  dangerous case loud and recoverable).
- **Recovery acknowledgement token** for the
  `MidRangeSquashException` escape hatch — deterministic per
  `(env, squash, missing-versions)` so retries reproduce the same token,
  but accidental copy-paste from a sibling environment is rejected.

### Added

- `[Migration(version, Replaces = ..., ReplacesRange = ...)]` — squash declaration.
- `MigrationRecordKind` enum (`Migration`/`Squash`/`Baseline`).
- `MigrationRecord.Checksum` + `Kind` + `Replaces` (long[]).
- `MigrationLedgerIntegrityException` — refuses inconsistent `Kind`/`Replaces` rows.
- `MidRangeSquashException` — partial-coverage refusal with three documented recovery paths.
- `MigrationApplyMode` enum (`Fresh`/`PartialCatchUp`) plus `MigrationContext` ambient context with `IsFreshInstall` back-compat sugar.
- `IChecksumStrategy` + `DefaultChecksumStrategy` — deterministic SHA-256 over `(typeof.FullName, Version)`.
- `WritePrecondition` (`None`/`MustNotExist`) + `WriteOutcome`
  (`Created`/`AlreadyExistsBenign`/`PreconditionFailed`).
- `IMigrationRecordStore` gains
  `WriteAsync(MigrationRecord, WritePrecondition, CancellationToken) → WriteOutcome`,
  `IntersectWithAppliedAsync`, and `IntersectWithSquashedAsync` — all with safe
  default-interface-method implementations so v2 record stores compile and run
  unchanged.
- `Hyperbee.Migrations.Squash` namespace with the strategy contract
  (`ISquashStrategy`, `SquashGenerationResult`, `ITopologySignature`,
  `IDataOpClassifier`, `ISnapshotCanonicalizer`, `ISquashVerifier`,
  `SquashStrategyDescriptor`).
- `Hyperbee.Migrations.Resources` namespace with `ResourceFormat`,
  `ResourceFormatDetector`, and `ScriptStatementSplitter` for the universal
  script form.
- Postgres squash components (`PostgresTopologySignature`,
  `PostgresStatementClassifier` + `PostgresStatementSplitter`,
  `PostgresSnapshotCanonicalizer`, `PostgresDataOpClassifier`,
  `PgDumpSnapshotStrategy`, `PostgresSquashVerifier`,
  `PostgresMigrationSourceScanner`).
- Aerospike squash components (`AerospikeTopologySignature`,
  `AerospikeStatementClassifier` + `AerospikeStatementKind`,
  `AerospikeSnapshotCanonicalizer`, `AerospikeDataOpClassifier`,
  `InfoSnapshotStrategy` + `AerospikeSquashGenerationContext` +
  `AerospikeSnapshotCapture`, `AerospikeSquashVerifier`,
  `AerospikeMigrationSourceScanner`).
- OpenSearch squash components (`OpenSearchTopologySignature`,
  `OpenSearchStatementClassifier`,
  `OpenSearchSnapshotCanonicalizer` -- JSON-section canonical form with
  opaque painless preservation,
  `OpenSearchDataOpClassifier`,
  `RestStateDiffStrategy` + `OpenSearchSquashGenerationContext` +
  `OpenSearchSnapshotCapture`, `OpenSearchSquashVerifier`,
  `OpenSearchMigrationSourceScanner`).
- MongoDB squash components (`MongoDBTopologySignature`,
  `MongoDBStatementClassifier` + `MongoDBStatementKind`,
  `MongoDBSnapshotCanonicalizer` -- JSON-section canonical form with
  ephemeral strip catalog (uuid/readOnly/v/ns),
  `MongoDBDataOpClassifier`,
  `IntrospectionSnapshotStrategy` + `MongoDBSquashGenerationContext` +
  `MongoDBSnapshotCapture`, `MongoDBSquashVerifier`,
  `MongoDBMigrationSourceScanner`).
- Couchbase squash components (`CouchbaseTopologySignature`,
  `CouchbaseStatementClassifier` + `CouchbaseStatementKind`,
  `CouchbaseSnapshotCanonicalizer` -- JSON-section canonical form with
  deferred-build GSI state preservation (R-P3 OQ resolution: `state=online`
  dropped, `state=deferred` preserved, transient states throw at squash-time),
  `CouchbaseDataOpClassifier` -- parameterized N1QL `QueryAsync` /
  `AnalyticsQueryAsync` default-deny (R-P3 OQ resolution),
  `HybridStrategy` + `CouchbaseSquashGenerationContext` +
  `CouchbaseSnapshotCapture`, `CouchbaseSquashVerifier`,
  `CouchbaseMigrationSourceScanner`).
- `[DataMigration]` and `[StructuralOnly]` attributes -- the
  Roslyn-based source scanners refuse squash generation if a migration class
  matches the data-op heuristic without an explicit annotation.
- Generation-time fleet gate types: `SquashMetadata`, `SquashFleetGate`
  (`EnsureGenerable`), `MidRangeFleetException`. (The deploy-time half --
  `EnsureDeployable`, `StaleFleetMemberException`,
  `UnregisteredEnvironmentException` -- was cut before ship.)
- `RecoveryAcknowledgement` — deterministic 12-char token for the
  `recover from-mid-range` escape hatch.
- **Per-provider `MigrationRunner` subclasses** (`PostgresMigrationRunner`,
  `MongoDBMigrationRunner`, `CouchbaseMigrationRunner`,
  `OpenSearchMigrationRunner`, `AerospikeMigrationRunner`). Each provides
  a unique DI handle so multi-provider hosts can resolve and run each
  provider's runner independently. See the multi-provider
  hosts operator guide.
- **`IEphemeralProvisioner` abstraction (+ Couchbase sibling-container variant).**
  The per-provider squash CLI capture orchestrators consume an
  `IEphemeralProvisioner` for container provisioning, decoupling lifecycle
  from the apply/capture pipeline. Each Squash package ships a default
  Testcontainers-backed provisioner; the Couchbase package additionally
  ships `CouchbaseSiblingContainerProvisioner` for the case where the CLI
  itself runs inside a Docker container (CI pipelines, containerized
  operator tooling). Provider provisioners are DI-overridable: the
  default `{Provider}SquashProvider()` ctor wires the default
  Testcontainers impl; a second `(IEphemeralProvisioner)` ctor accepts
  a caller-supplied provisioner for integration tests and third-party
  embeddings.
- **5 end-to-end SquashProvider integration tests + CLI binary E2E.**
  One SquashProvider integration test per provider (Postgres,
  Aerospike, OpenSearch, MongoDB, Couchbase). Each test loads the
  corresponding sample assembly by path (`Assembly.LoadFrom`),
  discovers `IMigrationHost`, builds a `SquashRequest`, and invokes
  `provider.GenerateAsync` end-to-end. Determinism gate (C12): the
  Postgres variant runs `GenerateAsync` twice against the same sample
  and asserts byte-equal output. Couchbase tagged `LocalOnly` per F-1
  v3.0.1 follow-up (sibling-container model). `CliBinaryEndToEndTests`
  spawns the actual `hyperbee-migrations.exe` child process against
  the Postgres sample + a live Postgres Testcontainer and verifies the
  emitted `.sql`, `.metadata.json`, and `.summary.md` artifacts. All
  pass on net8.0, net9.0, and net10.0.
- **Plugin-style `AssemblyLoadContext` isolation for the CLI binary**
 . `MigrationAssemblyLoader` now defers shared-type
  identity to the Default ALC (so `IServiceCollection`,
  `IServiceProvider`, etc. type-match across the host/plugin boundary)
  AND probes the NuGet cache directly via the migration assembly's
  `.deps.json` for transitive packages that library projects don't
  carry in their bin folder. `SquashProviderRegistry.Discover`
  supplements the metadata reference closure with a directory scan so
  `<ProjectReference>` packages whose types the migration project
  doesn't directly use (a common shape for the Squash packages)
  still surface through discovery. Without this, the CLI binary
  reported "Discovered providers: <none>" or threw
  `MissingMethodException` at the first cross-ALC call. Set
  `HYPERBEE_CLI_ALC_TRACE=1` to surface every plugin-ALC resolution
  step on stderr when diagnosing an operator's load failure.
- **OpenSearch resource-runner: leaf-filename dashes preserved.**
  `OpenSearchResourceRunner.LoadBodyFromResource` no longer over-
  sanitizes leaf filenames. MSBuild's manifest-name rule converts
  dashes to underscores in folder segments but preserves them in leaf
  filenames; the prior shared-helper sanitization treated all dashes
  uniformly and silently failed to find resources like
  `WITH BODY @bodies/common-mappings-component.json` whose embedded
  manifest entry is `...bodies.common-mappings-component.json`.
- **MongoDB test container: mapped public port (not fixed 28017).**
  `MongoDbTestContainer` previously bound `28017:27017` as a fixed
  host port; the binding got retained by Windows HNS after Docker
  container teardown and surfaced as "port is already allocated" on
  the next test run. Mapped ports are allocated fresh per container
  and avoid the retention path entirely; downstream consumers read
  via `MongoDbTestContainer.ConnectionString` rather than assuming a
  fixed host:port.
- **OpenSearch ISM lifecycle DSL — `DROP POLICY` + `DETACH POLICY FROM INDEX`.**
  Closes the CREATE/APPLY/DETACH/DROP symmetry for ISM policy management. `DROP POLICY <id> [IF EXISTS]` deletes
  the policy via `DELETE _plugins/_ism/policies/<id>` (the cluster rejects
  with 409 if any index still references the policy -- run DETACH first).
  `DETACH POLICY FROM INDEX <pattern> [NO WAIT("<reason>")]` calls
  `POST _plugins/_ism/remove/<pattern>` and reports `updated_indices`
  count; zero-match is treated as an idempotent no-op (informational, not
  failure) so operator teardown scripts stay rerunnable. The legacy
  `_opendistro/_ism` endpoint prefix is honored automatically via the
  existing `IsmEndpointCapability` bootstrap. Both verbs participate in
  the data-op classifier as structural ops (squash-replaceable).

### Changed (back-compat preserved)

- **F-1 partial close -- CouchbaseRunnerTest now runs in CI.** The
  prior LocalOnly tag on `CouchbaseRunnerTest` is removed; the test
  now passes in CI on net8/9/10. Two fixes:
  (1) Pin `couchbase:community-7.6.2` (was: Testcontainers.Couchbase
  default of 7.0.2-community). 7.0.2 had a planner-catalog refresh
  issue for new scopes/collections that surfaced as
  `IndexFailureException 12021 "Scope not found in CB datastore"` on
  CREATE PRIMARY INDEX; 7.6.x ships the fix.
  (2) Bump `retryCount` from 3 to 60 on
  `CouchbaseTestContainer.ConfigureCouchbaseAsync`'s admin-API wait
  (and from 1 to 150 on the bucket-ready wait). `retryCount` is the
  real ceiling -- previously capped the budget at 15 seconds, too
  tight for 7.6.2's ~12s warmup on a CI runner.
- **F-1 v3.0.1 -- 6 Couchbase squash tests remain LocalOnly** for a
  SEPARATE issue: the host-side cluster-map redirect. The Couchbase
  SDK bootstraps via the host-mapped mgmt port, receives a cluster
  map advertising internal Docker addresses (172.17.0.2:11210), tries
  to connect there, and gets "response ended prematurely". The
  `?network=external` query parameter requires
  `setupAlternateAddresses` to be configured on the server -- the
  Testcontainers.Couchbase library default setup callback does NOT
  configure alt-addresses, so host-side SDK connections to an
  isolated Couchbase container fail. The two unblocked paths are
  (a) `CouchbaseSiblingContainerProvisioner` (scheduled for v3.0.1)
  where the test/CLI process runs as a container on the same Docker
  network, or (b) calling `setupAlternateAddresses` on the server.
  Tests gated: `CouchbaseSquashDeterminismTests`,
  `CouchbaseSquashVerificationTests`,
  `CouchbaseSquashProviderIntegrationTests`. Squash correctness
  is byte-tested by 192 Couchbase unit tests in
  `Hyperbee.Migrations.Squash.Tests`.
- **Per-provider integration matrix in CI** (run_tests.yml). Each
  Postgres/Aerospike/MongoDB/OpenSearch/Couchbase job spawns ONLY its
  own provider's containers (via `HYPERBEE_TESTS_PROVIDERS_ONLY`) and
  runs ONLY tests targeting that provider (via `FullyQualifiedName`
  filter). Eliminates the resource pressure that came from one job
  spinning up all 5 provider containers simultaneously on a
  4-CPU / 16 GB GitHub-hosted runner -- the pressure was amplifying
  eventual-consistency races inside Couchbase Server and surfacing
  them as test flakiness. Unit tests run separately because they need
  no containers at all. `MultiProviderHostIntegrationTests` gets its
  own job with Postgres + MongoDB.
- **Couchbase Squash provider package ships** -- the fifth and final
  ISquashProvider implementation for the v3.0 CLI extensibility
  cascade. `CouchbaseSquashProvider` spins ephemeral Couchbase Server
  containers via `Testcontainers.Couchbase`, applies migrations through
  the discovered `IMigrationHost`, and captures via the shared
  `CouchbaseSnapshotCapture` helper. RB-3 fleet readiness probe runs
  N1QL `SELECT RAW MAX(...) FROM <bucket>.<scope>.<collection>` against
  the ledger keyspace; reads bucket/scope/collection from fleet manifest
  topology overrides. `--provider-option bucket-name=<name>` required
  for codegen (the snapshot scope is the bucket).
  `CouchbaseRestApiService` is promoted from internal to public so the
  Squash package can construct it without InternalsVisibleTo coupling.
- **CLI uses collectible `AssemblyLoadContext` for the migration assembly.**
  Previously used `Assembly.LoadFrom`, which loads into the default ALC
  and prevents unload. The collectible ALC (`MigrationAssemblyLoader`)
  resolves transitively-referenced assemblies from the migration project's
  output directory and unloads cleanly when the verb completes -- safe
  for embedding the CLI in long-running hosts.
- **`CouchbaseRecordStore.IntersectWithAppliedAsync` rewritten to single N1QL
  `USE KEYS` round-trip.** Previously fanned out N parallel `ExistsAsync`
  KV probes -- a 500-migration squash auto-mark opened 500 concurrent
  KV connections, risking throttle / retry storms on smaller clusters.
  The new path issues `SELECT RAW META(d).id FROM <keyspace> d USE KEYS $ids`
  for a primary-key index hit; semantically identical, one round-trip,
  no fan-out.
- **MongoDB + OpenSearch Squash provider packages** ship as part of the
  five-provider CLI extensibility cascade. `MongoDBSquashProvider`
  spins ephemeral `mongo:7` containers via `Testcontainers.MongoDb`;
  `OpenSearchSquashProvider` spins ephemeral
  `opensearchproject/opensearch:2.18.0` containers via the generic
  `Testcontainers` package. Both route migration apply through the
  discovered `IMigrationHost` and emit `.pql` script form.
  RB-3 per-provider readiness probes ship in both (Mongo:
  N1QL-style aggregation over the migration ledger collection;
  OpenSearch: `_search` against the ledger index extracting the max
  version from record_id).
- **CLI is a thin dispatch shell over `ISquashProvider`.** The CLI
  assembly references zero provider packages; per-provider
  CLI implementations are discovered via the migration assembly's reference
  closure. NuGet package presence IS the registration: a migration project
  adds `Hyperbee.Migrations.Providers.{Provider}.Squash` to enable
  `hyperbee-migrations squash --provider {provider}` codegen. v3.0 ships
  `PostgresSquashProvider` and `AerospikeSquashProvider` (Week 2);
  MongoDB / OpenSearch / Couchbase follow in Week 3-4.
- **RB-4 (apply-path reflection) closed.** Provider CLI implementations
  route migration apply through the discovered `IMigrationHost`
  -- no more `ApplyToDataSourceAsync` static-method
  reflection convention. The host class is the single supported
  integration point.
- **R-5 (output file extension)**: emitted squash artifact filename uses
  `ISquashProvider.SquashFileExtension` instead of a hardcoded `.sql`.
  Postgres -> `.sql`; the four NoSQL providers -> `.pql`
  (the recommended script form).
- **R-8 (per-provider source scanner dispatch)**: scanner dispatch routes
  through `ISquashProvider.ScanSource` instead of hardcoding
  `PostgresMigrationSourceScanner.Scan`. Each provider's package exposes
  its own Roslyn scanner with provider-specific data-op heuristics.
- **R-4 (`--remove-originals` default to dry-run)**: the flag now LISTS
  matched files without deleting; actual deletion requires
  `--confirm-delete`. The version-delimited regex prevents false-positive
  matches against names that contain the version as a substring
  (`Squash_1000.cs` does not match when squashing version 100).
- **RB-3 (fleet readiness probe per-provider)**: `FleetReadinessProbe`
  (replaces v1's Postgres-only `FleetReadinessCheck`) dispatches to
  `ISquashProvider.ProbeLastAppliedVersionAsync`. Each provider's
  implementation reads schema / table / namespace / set / index names
  from the fleet manifest's `topology:` overrides; no more hardcoded
  `public.migrations`.
- **`recover from-mid-range` routes through `IMigrationHost`** (no longer
  Postgres-coupled at the CLI tier). Reads `--connection` + `--assembly`,
  activates the discovered host, persists the recovery row via the
  host's `IMigrationRecordStore`. Closes the Week 1 RB-2 "Postgres-only"
  caveat; all 5 providers participate via the host contract.
- **`recover from-mid-range` persists the acknowledgement to the ledger** so
  the runner picks it up on the next invocation, force-marks the mid-range
  squash without running its body, and deletes the recovery row. Previously
  the verb only validated the token and printed an audit summary -- the
  operator had no automated path from "token validated" to "fleet member
  unblocked"; the persisted recovery shipping in v3.0 closes that loop.
  Introduces `MigrationRecordKind.Recovery` (value 3); `RecoveryRecord` helper
  derives the deterministic row id from `(env, squashVersion)` and the
  payload from `(env, squashVersion, missing-versions)`; the runner
  re-verifies the token before consuming the row, so a stale acknowledgement
  from a previous incident with a different missing-set is rejected. v3.0
  CLI persists via Postgres only; the remaining four providers wire through
  the Week 2 `IMigrationHost` discovery contract.
- **README quick-start uses the typed `PostgresMigrationRunner` instead of the
  base `MigrationRunner`.** The base type works in single-provider hosts but
  throws in multi-provider hosts; the typed runner is the
  documented entry point either way. The README also flags the multi-provider
  pattern with a cross-link to the operator guide.
- **`squash --scan-source` is required by default; explicit bypass requires
  `--no-scan="<reason>"`** (>= 20 chars). Source scanning is the
  default-deny annotation gate; making it opt-in let operators ship squashes
  that silently elided data ops. The bypass form preserves operator
  autonomy (e.g. cluster-only scenarios with no source) while keeping the
  choice auditable.
- **`squash --fleet-manifest` is required by default; explicit bypass requires
  `--no-fleet-manifest="<reason>"`** (>= 20 chars). The fleet readiness gate degraded to a zero-phase no-op when the manifest was
  omitted, hiding mid-range fleet members. The bypass is for solo-environment
  squashes only.
- **CLI `ArgParser` whitelists flags per verb** and rejects unknown long-options
  with a did-you-mean suggestion (Damerau-Levenshtein-lite over the
  per-verb known-flag set). A non-boolean flag missing its value
  (e.g. `--connection --range 1-2`) now throws "flag --connection requires
  a value" instead of being silently treated as the string `"true"`.
  Boolean flags (`--remove-originals`, `--regenerate`) retain value-less
  semantics.
- **Fleet manifest YAML loader rejects unknown keys** instead of silently
  swallowing them. The previous `IgnoreUnmatchedProperties()` call let typos
  through (`squash-overides` parsed cleanly, `expries: 2026-06-01` produced
  the default 30-day window) -- giving the operator the illusion that the
  manifest was honored. v3.0 throws `MigrationException` wrapping the
  YamlDotNet line/column on any unknown key.
- **`RegisterBaseAliases` removes only helper-owned descriptors when a second
  provider registers.** Previously the second-provider flip called
  `RemoveAll<MigrationOptions>` / `RemoveAll<IMigrationRecordStore>` /
  `RemoveAll<MigrationRunner>`, which also wiped any user-supplied
  registrations made before the first `AddXxxMigrations` call -- a
  test-harness footgun where a bespoke fake store registered first vanished
  as soon as a real provider was added. The marker now captures the
  helper-installed `ServiceDescriptor` instances on first registration and
  removes only those on the flip; user-supplied descriptors survive. In
  multi-provider mode the throwing factory still poisons base-type
  resolution by design (operators resolve typed runners) -- R-9's guarantee
  is "your descriptor is not destroyed", not "your descriptor wins base-type
  resolution".
- **`AddCouchbaseMigrations` validates `BucketName` at options-factory time.**
  Missing or whitespace-only `BucketName` now throws
  `InvalidOperationException` with an operator-friendly message naming the
  field plus the canonical fix (`opts.BucketName = "..."`). Previously the
  failure surfaced as an obscure `NullReferenceException` inside the Couchbase
  SDK on the first `BucketAsync(null)` call.
- **`MidRangeSquashException` prints the recovery acknowledgement token** in
  its message and exposes it as `RecoveryToken` on the exception itself, so
  operators have the token on hand during incident response without
  recomputing it. New `MigrationOptions.EnvironmentName` property feeds the
  token derivation; when unset, the token is computed against an `<unset>`
  sentinel and the exception message includes a remediation note. Per
- **Runner snapshots the applied set once at startup** instead of issuing a
  per-migration `ExistsAsync` round-trip. The loop now consults the in-memory
  snapshot to decide skip-vs-run. On a 500-migration project the runner
  formerly held the fleet lock for 500 sequential round-trips of nothing-but-
  existence-probes; the snapshot collapses that to one bulk realtime read.
  Up direction is correctness-stable (Up only adds records); Down direction
  uses the start-of-run "exists?" answer, which is the correct semantic
  (Down should revert what was present at the start, not chase concurrent
  writers). The audit's PA-8 finding
  (count-only optimization of the prior `IsLedgerEmptyAsync` helper) is
  dissolved by this change -- the full applied set is now consumed
  pervasively, so sending all ids is fully justified.
- **`MigrationOptions.LockingEnabled` default flipped to `true`.** Production-grade safety:
  the lazy path (call `AddPostgresMigrations(...)` and run) now acquires the provider's
  native distributed lock. Operators who deliberately want lockless dev/test runs must
  set `opts.LockingEnabled = false` explicitly. Existing consumers who never set the
  property pick up locking automatically on upgrade -- if you have a CI deployment that
  intentionally races (e.g., test fixtures that nuke + recreate the database between
  runs), set the property explicitly.
- All five provider record stores override `IntersectWithAppliedAsync` with a
  single-round-trip realtime read (Postgres `WHERE = ANY`, MongoDB
  `find _id $in` with majority+primary, Couchbase parallel `ExistsAsync`,
  Aerospike `BatchGet`, OpenSearch `_mget realtime=true`).
- **All five provider record stores override `IntersectWithSquashedAsync`** for
  transitive squash satisfaction. Postgres uses
  `WHERE kind=1 AND replaces && ARRAY[...]`; MongoDB uses `find { kind: 1, replaces: { $in: [...] } }`;
  Couchbase uses N1QL `WHERE kind = 1 AND ANY v IN replaces SATISFIES v IN [...] END`;
  OpenSearch uses `_search` with a `terms` filter on `replaces`; Aerospike uses a
  filtered server-side scan on `Kind=Squash` with client-side replaces-array intersection
  (R-15 -- previously the CHANGELOG incorrectly stated this override was deferred;
  the code at `AerospikeRecordStore.cs:309-361` has shipped the implementation from
  v3.0 day one).
- **`IMigrationRecordStore.IntersectWithSquashedAsync` DIM default is now fail-loud.**
  The DIM previously returned an empty set silently, which let mature
  environments that auto-marked an inner squash misclassify as `Fresh` against
  an outer squash. v3.0 throws `NotSupportedException` with a remediation
  message naming the store type the first time the runner reconciles a
  `Kind=Squash` descriptor against a store that hasn't overridden the method.
  v2 stores without any squash usage are untouched -- the runner reaches this
  method only when a squash descriptor is being processed.
- OpenSearch ledger index strict mapping extended with `kind` (byte) and
  `replaces` (long[]) fields. Existing v2-era indices receive an additive
  `PUT _mapping` patch on bootstrap, idempotent and IAM-aware.
- `MigrationDescriptor` (previously a private record on `MigrationRunner`)
  is now a public core type so squash strategies can consume it.
- **`MigrationRunner` accepts `ILoggerFactory` in addition to
  `ILogger<MigrationRunner>`.** The new
  primary constructor takes `ILoggerFactory` and creates a logger
  categorized under the concrete runtime type so per-provider subclass
  instances log under their own type names
  (e.g. `Hyperbee.Migrations.Providers.Postgres.PostgresMigrationRunner`).
  The original `ILogger<MigrationRunner>` constructor remains for back-
  compat. Operators tailing logs by category may need to update filters.
- **Multi-provider hosts**: calling `Add{Provider}Migrations` for more
  than one provider on the same `IServiceCollection` previously caused
  silent shadowing — only the last-registered provider's runner ran.
  The base `MigrationRunner` / `MigrationOptions` / `IMigrationRecordStore`
  resolutions now throw `InvalidOperationException` with a clear,
  actionable message when multiple providers are registered; resolve
  the typed `{Provider}MigrationRunner` explicitly. Single-provider
  hosts are unaffected. (See the multi-provider hosts
  operator guide at `docs/site/multi-provider-hosts.md`.)

### Pre-ship hardening

The v3.0 pre-ship audit closed the following before release. No behavior
change for correctly-configured consumers; these are robustness,
doc-accuracy, and dead-code items.

- **Couchbase GSI rebalance flake fixed at the root.** Index DDL during an
  index-service rebalance ("rebalance in progress") was retried blindly,
  leaving create-after-create and create-after-drop races. The provider now
  exposes a single `CouchbaseIndexRetry` helper:
  `WithRebalanceRetryAsync` (one 60x3s backstop -- single source of truth for
  the retry budget), `WaitForIndexReadyAsync` (delegates to the SDK
  `WatchIndexesAsync`; unnamed primary watched as `#primary`), and
  `WaitForIndexDroppedAsync` (polls `GetAllIndexesAsync` until the index is
  gone). `CouchbaseRecordStore` and `CouchbaseResourceRunner` both route
  through it; the prior triplicated rebalance-retry loop is consolidated.
  A second axis was closed for the squash integration fixtures: cluster
  idle (KV `rebalance` task) is necessary but not sufficient for GSI DDL --
  the index service runs its own initial topology placement on a fresh
  cluster that the cluster-tasks endpoint does not surface. The isolated
  Couchbase test container now performs a bounded indexer-DDL warmup
  (sentinel create/ready/drop) before any test body, so the index service
  is provably past initial placement before the first real CREATE INDEX.
  The CI per-provider matrix is green 23/23 with the 6 previously-LocalOnly
  Couchbase squash tests now running in CI via configured alternate addresses.
- **Aerospike lock-disabled readiness gate.** `AerospikeRecordStore.InitializeAsync`
  previously only checked `_client.Connected`; on the lock-disabled path the
  first ledger read could hit a not-yet-warm cluster. It now runs a sentinel
  probe filtered by the existing `IsTransientClusterError` predicate with a
  60s bound, throwing a clear `MigrationException` on timeout.
- **Documentation corrections.** `docs/site/squashing-migrations.md`: removed
  the stale `ApplyToDataSourceAsync` apply-path (the CLI applies via the
  discovered `IMigrationHost`), corrected the CLI invocation example and the
  `recover from-mid-range` flag list to match `RecoverVerb`, and fixed the
  Aerospike `IntersectWithSquashedAsync` transitivity caveat. `CHANGELOG.md`
  internal contradiction on the Aerospike override reconciled (R-15 shipped).
  `docs/site/supported-versions.md`: non-ASCII em-dashes replaced (just-the-docs
  ASCII constraint). Top-level `README.md`: added a "What's new in v3.0" section.
- **Dead code removed.** `ICouchbaseRestApiService.GetNodeStatusesAsync`
  (+impl, +`RestApi.GetNodeStatuses`), `GetClusterInfoAsync` (+impl; the
  still-used `RestApi.GetClusterInfo` is retained), and the no-timeout
  `WaitUntilBucketReadyAsync` overload had no callers and were deleted.
- **Two confirm-intent decisions recorded.** `NullSquashStrategy` is retained
  as a public extension point (no first-party provider uses it); the
  deploy-time fleet gate (`SquashFleetGate.EnsureDeployable` +
  `StaleFleetMemberException` + `UnregisteredEnvironmentException`) was cut
  as redundant before ship.
- **Accidental-drift cleanup.** MongoDB / Postgres `appsettings.json` Serilog
  `Override` key corrected from the copy-pasted `"Couchbase"` to `"MongoDB"` /
  `"Npgsql"`. Couchbase runner DI helpers renamed to the `Add{Provider}Provider`
  / `Add{Provider}Migrations` convention used by the other four. Stale test
  namespace `Hyperbee.Migrations.Tests.Squash.Cli` -> `.Squash`.

### Breaking changes (with safe back-compat paths)

1. **`IMigrationRecordStore` gains three methods.** Custom implementations
   compile and run unchanged via the DIM defaults (`WriteAsync(record, ...)`
   delegates to legacy `WriteAsync(string)`; `IntersectWithAppliedAsync` falls
   back to a per-id `ExistsAsync` loop; `IntersectWithSquashedAsync` returns an
   empty set). Override these to opt into squash support.

2. **Provider record-store schemas gain `Checksum` + `Kind` columns/fields.**
   Migration is automatic and idempotent on first v3 apply. Pre-existing rows
   read as `Checksum=null, Kind=Migration` and pass integrity validation.

   - Postgres: `ALTER TABLE ADD COLUMN IF NOT EXISTS` for `checksum` and
     `kind` (with `CHECK (kind IN (0,1,2))`) and `replaces` (`bigint[]`).
   - Aerospike, Couchbase, MongoDB: additive bins / fields; sparse on
     pre-existing records.
   - OpenSearch: additive `PUT _mapping` patch (see Changed above).

### Operational notes

- **Squash is operationally one-way.** Once committed, original migration source
  files are removed. Rollback to v2 against a squashed ledger is unsupported;
  the documented recovery is backup-restore.
- **Mixed-version fleet hazard.** Don't run v2 and v3 against the same ledger
  simultaneously; deploy v3 to all environments before squashing. Safety nets:
  the generation-time fleet readiness gate (`MidRangeFleetException`, refuses
  to create a squash that would strand a listed fleet member) and the wired
  apply-time refusal (`MidRangeSquashException`, refuses a mid-range
  environment loudly with `recover from-mid-range` recovery). The deploy-time
  fleet-staleness gate was cut as redundant before ship.

### Documentation

- [Squashing migrations](docs/site/squashing-migrations.md) — the full operator guide
- [Resource migrations](docs/site/resource-migrations.md) — the `.pql` script form + `.down.pql` reversibility
- [Multi-provider hosts](docs/site/multi-provider-hosts.md)
- [Upgrade guide v2 → v3](docs/guides/upgrading-from-v2.md)

[3.1.0]: https://github.com/Stillpoint-Software/hyperbee.migrations/releases/tag/v3.1.0
[3.0.0]: https://github.com/Stillpoint-Software/hyperbee.migrations/releases/tag/v3.0.0
