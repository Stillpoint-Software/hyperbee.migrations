---
layout: default
title: How Squash Works
description: "How each Hyperbee.Migrations provider captures its schema for a squash, and how to supply your own temporary database."
section: Reference
nav_order: 5
---

# How Squash Works

## Provider coverage

Every provider ships squash codegen. Each provider's strategy
canonicalizes the snapshot in its own way (pg_dump for Postgres;
`sqlite_schema` for SQLite; `DESCRIBE SCHEMA` for Cassandra; `DescribeTable` for DynamoDB; `SHOW CREATE` for MySQL; a DacFx package for SQL Server;
pipeline + index + template + ISM-policy diff for
OpenSearch; collection + secondary-index diff for Couchbase / MongoDB;
secondary-index diff for Aerospike), but the orchestration -- fleet readiness
gate, verification round, ledger-record shape, recovery semantics -- is identical.

| Provider | Snapshot mechanism | Strategy class | Body output |
|---|---|---|---|
| Postgres | `pg_dump --schema-only` against an ephemeral container | `PgDumpSnapshotStrategy` | `.sql` text (`ContentKind.SqlText`) |
| CockroachDB | `SHOW CREATE` against an ephemeral container | `PgDumpSnapshotStrategy` | `.sql` text (`ContentKind.SqlText`) |
| Cassandra | `DESCRIBE SCHEMA` | `CassandraSquashProvider` | `.cql` text (`ContentKind.SqlText`) |
| DynamoDB | `DescribeTable`, plus the requests for settings that DynamoDB Local does not store | `DynamoDBSquashProvider` | `.pql` statements (`ContentKind.SqlText`) |
| MySQL | `SHOW CREATE` for each object | `MySqlSquashProvider` | `.sql` text (`ContentKind.SqlText`) |
| SQL Server | DacFx package, extracted from an ephemeral container | `SqlServerSchemaStrategy` | `.sql` text with `GO` (`ContentKind.SqlText`) |
| SQLite | `sqlite_schema`, read from a temp-file database | `SchemaSnapshotStrategy` | `.sql` text (`ContentKind.SqlText`) |
| Aerospike | `info` commands: `namespaces`, `sindex/<ns>`, `udf-list` | `InfoSnapshotStrategy` | `CREATE INDEX` statements (`ContentKind.SqlText`) |
| OpenSearch | REST reads of pipelines, indices, templates and ISM policies | `RestStateDiffStrategy` | OpenSearch statements with JSON bodies (`ContentKind.SqlText`) |
| MongoDB | `listCollections` + per-collection `Indexes.List` admin commands | `IntrospectionSnapshotStrategy` | `RUN COMMAND` statements (`ContentKind.SqlText`) |
| Couchbase | Bucket and collection management APIs + `/indexStatus` (REST) | `HybridStrategy` | N1QL and `CREATE BUCKET` statements (`ContentKind.SqlText`) |

Every provider generates squashes, and each one implements the same single
interface, `ISquashProvider`.

## Ephemeral database provisioning

Each provider's snapshot capture round provisions a clean ephemeral
database (a container, or a temp file for SQLite), applies the migration range against it, and reads the
canonical schema state. The provisioning lifecycle goes through
`IEphemeralProvisioner` (in `Hyperbee.Migrations.Squash`):

```csharp
public interface IEphemeralProvisioner
{
    Task<IEphemeralFixture> ProvisionAsync(
        IReadOnlyDictionary<string, string> hints,
        CancellationToken cancellationToken);
}
```

Every per-provider Squash package ships:

- A default provisioner (Testcontainers-backed, except for SQLite) that the
  `{Provider}SquashProvider` default constructor consumes.
- A `(IEphemeralProvisioner)` constructor on
  `{Provider}SquashProvider` so callers can supply an alternate
  provisioner. Useful for integration tests that need to pre-stage a
  container, for embedding the squash codegen in a long-running host,
  or for third-party provisioning shapes (sibling-container, podman,
  remote Docker daemon).

Couchbase additionally ships `CouchbaseSiblingContainerProvisioner`
for the case where the CLI itself runs inside a Docker container.
The sibling-container variant provisions Couchbase on the same Docker
network as the CLI's parent container and returns the fixture with
`network-alias` metadata; the snapshot capture client routes via the
alias instead of through the operator's host network. Operators
running the CLI from a non-containerized workstation use the default
Testcontainers provisioner without thinking about it.

## Re-squash transitivity

The `IMigrationRecordStore.IntersectWithSquashedAsync` per-provider
override enables transitive squash auto-mark: a v3 application can apply
a squash that *itself* replaces an earlier squash, and the runner will
correctly recognize the intermediate squash as satisfied.
**Every provider ships the full transitive override** -- Postgres,
Aerospike, MongoDB, OpenSearch, Couchbase, Cassandra, DynamoDB, MySQL, SQL Server, and SQLite. The
`IMigrationRecordStore` DIM default for this method is fail-loud (it
throws rather than silently returning an empty set), so a future
third-party provider that forgets the override fails visibly instead of
silently dropping re-squash transitivity.
