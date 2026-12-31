---
layout: default
title: Supported Versions
description: "The .NET runtimes, database servers, and client SDK versions that Hyperbee.Migrations is built and tested against."
section: Reference
nav_order: 4
---

# Supported Versions

This page documents the .NET runtimes, provider servers, and client SDK
package versions that Hyperbee.Migrations is built and tested against. It
is intended for operators evaluating whether their environment is
supported and for developers deciding which target framework or provider
version to validate their migrations against. Numbers below are taken
directly from the source repository -- the integration test containers
under `tests/Hyperbee.Migrations.Integration.Tests/Container/` and the
central package list in `Directory.Packages.props`.

## .NET runtimes

| Runtime          | Status    | Build the application resolves |
|------------------|-----------|--------------------------------|
| .NET 11.0 (STS)  | Supported | `net11.0`                      |
| .NET 10.0 (LTS)  | Supported | `net10.0`                      |
| .NET 9.0 (STS)   | Works     | `netstandard2.1` or `net8.0`   |
| .NET 8.0 (LTS)   | Works     | `netstandard2.1` or `net8.0`   |

The core library and the Cassandra, DynamoDB, MongoDB, MySQL, OpenSearch, and SQLite packages target `net11.0`,
`net10.0`, and `netstandard2.1`. The Aerospike, Couchbase, Postgres,
and SQL Server packages target `net11.0`, `net10.0`, and `net8.0`, because their
database clients publish no usable netstandard build. .NET 8.0 and 9.0 reached end of
support on 2026-11-10; applications on them keep working through those
downlevel builds.

CI runs the unit tests on `net11.0` and `net10.0`, and again on the .NET 8
runtime against the downlevel builds. Integration tests run on `net10.0`
(ADR-0031).

## Provider servers

The "Tested against" column lists the Docker image or version that the
integration test containers spin up on each CI run. The "Minimum
supported" column is a conservative floor -- typically one major version
below the tested version -- that the provider implementations are
expected to function against. Operators on older releases should treat
the floor as a soft guarantee and validate against their own fixtures.

| Provider   | Tested against                          | Minimum supported | Notes                                                                                                                                                              |
|------------|-----------------------------------------|-------------------|--------------------------------------------------------------------------------------------------------------------------------------------------------------------|
| Aerospike  | `aerospike/aerospike-server:latest` (CE 7+) | 6.x               | Lock and ledger sets are created on first run. The namespace must allow records with TTL -- set `DEFAULT_TTL > 0` if using the official Docker image (see test container).         |
| Couchbase  | `couchbase:community-7.6.2`             | 7.0               | Provider creates bucket / scope / collection on first run. The configured user needs roles with bucket-create and collection-create.                               |
| Cassandra  | `cassandra:5.0`, `scylladb/scylla:2025.1` | 4.0             | ScyllaDB is supported through the same package. |
| DynamoDB   | `amazon/dynamodb-local:3.3.2`           | n/a               | A managed service without versions. CI tests against DynamoDB Local, not against AWS. |
| MongoDB    | `mongo:6.0`                             | 6.0               | Replica set or standalone are both fine. The provider does not require multi-document transactions.                                                                |
| MariaDB    | `mariadb:11.8`                          | 10.6              | Uses the MySQL provider. The database must exist. |
| MySQL      | `mysql:8.4`                             | 8.0               | The database must exist. |
| OpenSearch | `opensearchproject/opensearch:2.18.0`   | 2.0               | AWS Managed OpenSearch is supported via the AWS extension package using SigV4 auth. The bootstrap probes `_plugins/_ism` vs `_opendistro/_ism` for AWS domain compatibility. |
| PostgreSQL | `postgres:15.1`                         | 14                | The configured role needs `CREATE` on the target schema during `InitializeAsync` so the runner can create its ledger table.                                        |
| CockroachDB | `cockroachdb/cockroach:v26.4.3`      | 25.4              | Uses the PostgreSQL provider. Failed migrations are not rolled back. See [PostgreSQL](postgresql.html#cockroachdb-and-yugabytedb).                                 |
| YugabyteDB | `yugabytedb/yugabyte:2025.2.9.1-b3`     | 2025.2            | Uses the PostgreSQL provider. Failed migrations are not rolled back. See [PostgreSQL](postgresql.html#cockroachdb-and-yugabytedb).                                 |
| SQL Server | `mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04` | 2016 | The database must exist. The login needs `CREATE SCHEMA` and `CREATE TABLE` on the first run. Azure SQL uses the same client and T-SQL, but CI does not test against it. |
| SQLite     | 3.53.4 and 3.54.0, bundled              | 3.24              | There is no server: `Microsoft.Data.Sqlite` brings the engine. 3.24 is the first version with `ON CONFLICT DO UPDATE`, and matters only if you replace the bundled engine. |

## Client SDK package versions

These are the central-managed versions in `Directory.Packages.props`,
except Npgsql 11 and the `net8.0` SqlClient, which the packages that use them
set in their own project files.
Override at the project level only when a specific consumer constraint
requires it; mismatches between the runner and the provider library are
not supported.

There is no entry for `AWSSDK.Core`: the AWS service packages bring in the
version they need.

| Package                                       | Version   |
|-----------------------------------------------|-----------|
| Aerospike.Client                              | 8.6.0     |
| CouchbaseNetClient                            | 3.10.2    |
| Couchbase.Extensions.DependencyInjection      | 3.10.2    |
| Couchbase.Extensions.Locks                    | 5.0.1     |
| CassandraCSharpDriver                         | 3.23.0    |
| AWSSDK.DynamoDBv2                             | 4.1.100.1 |
| MongoDB.Driver                                | 3.14.2    |
| MongoDB.Bson                                  | 3.14.2    |
| OpenSearch.Client                             | 2.4.0     |
| OpenSearch.Net                                | 2.4.0     |
| OpenSearch.Net.Auth.AwsSigV4                  | 2.4.0     |
| AWSSDK.SecurityToken (OpenSearch.Aws only)    | 4.1.100.1 |
| Npgsql (`net10.0`, `net11.0`)                 | 11.0.0    |
| Npgsql (`net8.0`)                             | 10.0.4    |
| Npgsql.DependencyInjection (`net8.0` only)    | 10.0.4    |
| MySqlConnector                                | 3.1.0     |
| Microsoft.Data.SqlClient (`net10.0`, `net11.0`) | 8.0.0   |
| Microsoft.Data.SqlClient (`net8.0`)           | 7.1.2     |
| Microsoft.Data.Sqlite (`net10.0`, `net11.0`)  | 11.0.1    |
| Microsoft.Data.Sqlite (`netstandard2.1`)      | 10.0.16   |

## NuGet versioning policy

- Each package uses semantic versioning and has its own version
  (ADR-0032). A release publishes only the packages that changed, so the
  packages in one application can carry different versions.
- Each provider package declares the lowest `Hyperbee.Migrations` it
  needs. A provider's major version never trails the major of the core
  package it references.
- Patch and minor versions add behavior without breaking source
  compatibility. Upgrade a provider and its `.Squash` package together.
- The client SDK versions above are published as **minimums**, not caps:
  NuGet resolves the highest version anything in the consuming app asks
  for. When a client SDK ships a new major version whose types appear in
  our public API (for example `ConnectionSettings` and `AWSCredentials` on
  the OpenSearch factories), adopting it is a major release of that
  provider only. Npgsql 11 moved the Postgres packages to 5.0 this way.
- See [CHANGELOG.md](https://github.com/Stillpoint-Software/hyperbee.migrations/blob/main/CHANGELOG.md)
  for release-by-release detail.

## Operating systems

The library is pure .NET and runs anywhere .NET runs. Integration tests
run on Linux (Ubuntu 24.04 in CI, Windows + WSL2 or native Linux
locally). Docker engine is required for integration tests; Docker
Desktop on macOS and Windows or native Docker on Linux all work.

## End-of-support policy

- We follow Microsoft's .NET support lifecycle: LTS releases are
  supported for 3 years, STS for 18 months. After a runtime falls out
  of Microsoft's support window it drops from the test matrix and may
  be dropped from the multi-target list at the next major version.
- Provider versions: the minimum supported version moves up at most
  once per major version, with at least 6 months of advance notice in
  the changelog before the floor changes.
