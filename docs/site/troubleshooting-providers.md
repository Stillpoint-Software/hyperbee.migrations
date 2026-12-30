---
layout: default
title: Provider Errors
description: "Errors that come from one database: Aerospike, Couchbase, MongoDB, OpenSearch, PostgreSQL, and SQLite, with causes and recovery steps."
section: Maintaining migrations
nav_order: 5
---

# Provider Errors

For errors that any provider can give, see [Troubleshooting](troubleshooting.html).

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

## Symptom: MongoDB squashes never take effect, and replaced migrations keep re-running

**Cause:** A defect in the MongoDB provider, versions 3.0.0 and 3.1.0 only. The query that decides whether a squash already covers a set of versions named one of its fields with a raw string rather than a typed expression, so the name it asked for did not match the name the ledger writer produced. The query matched nothing, every time.

There is no error and no failed run. The only visible effect is that migrations a squash is supposed to subsume are treated as outstanding and run again on every invocation, which is silent unless those migrations are non-idempotent.

**Recovery:** Upgrade the provider package to 3.2.0 or later. Existing ledger rows are unaffected and no data migration is needed. The fix corrects the query to match what was already being written.

To confirm the fix is active, write a squash row and check that `IntersectWithSquashedAsync` returns its replaced versions.

See [Squashing Migrations](squashing-migrations.html) and [MongoDB](mongodb.html).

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

## Symptom: SQLite "database is locked"

```
Microsoft.Data.Sqlite.SqliteException: SQLite Error 5: 'database is locked'.
```

**Cause:** SQLite allows one writer per file, and the write waited longer than the connection's timeout (30 seconds by default). Inside a migration, the usual cause is a resource script followed by a write on a connection the migration opened itself. The script keeps the write lock until the migration ends.

**Recovery:**

- Move the code that opens its own connection into a separate migration.
- Otherwise, find the other process that is writing to the file, or raise `Default Timeout` in the connection string.

See [SQLite](sqlite.html).
