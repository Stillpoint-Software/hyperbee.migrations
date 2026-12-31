---
layout: default
title: Providers
nav_label: Compare Providers
description: "Compare the Hyperbee.Migrations providers for Aerospike, Cassandra, Couchbase, DynamoDB, MongoDB, MySQL, OpenSearch, PostgreSQL, SQL Server, and SQLite, and find the pages for yours."
section: Providers
nav_order: 0
---

# Providers

A provider connects Hyperbee.Migrations to one database. It keeps the ledger and the lock in that database, and it runs scripts in that database's language. Migration classes, versions, profiles, and schedules work the same with every provider.

## Packages

| Provider | Package | Runner to resolve |
|----------|---------|-------------------|
| [Aerospike](aerospike.html) | `Hyperbee.Migrations.Providers.Aerospike` | `AerospikeMigrationRunner` |
| [Cassandra](cassandra.html) | `Hyperbee.Migrations.Providers.Cassandra` | `CassandraMigrationRunner` |
| [Couchbase](couchbase.html) | `Hyperbee.Migrations.Providers.Couchbase` | `CouchbaseMigrationRunner` |
| [DynamoDB](dynamodb.html) | `Hyperbee.Migrations.Providers.DynamoDB` | `DynamoDBMigrationRunner` |
| [MongoDB](mongodb.html) | `Hyperbee.Migrations.Providers.MongoDB` | `MongoDBMigrationRunner` |
| [MySQL](mysql.html) | `Hyperbee.Migrations.Providers.MySql` | `MySqlMigrationRunner` |
| [OpenSearch](opensearch.html) | `Hyperbee.Migrations.Providers.OpenSearch` | `OpenSearchMigrationRunner` |
| [PostgreSQL](postgresql.html) | `Hyperbee.Migrations.Providers.Postgres` | `PostgresMigrationRunner` |
| [CockroachDB and YugabyteDB](postgresql.html#cockroachdb-and-yugabytedb) | `Hyperbee.Migrations.Providers.Postgres` | `PostgresMigrationRunner` |
| [SQL Server](sqlserver.html) | `Hyperbee.Migrations.Providers.SqlServer` | `SqlServerMigrationRunner` |
| [SQLite](sqlite.html) | `Hyperbee.Migrations.Providers.Sqlite` | `SqliteMigrationRunner` |

Each package brings the core library with it. For OpenSearch on AWS, also add `Hyperbee.Migrations.Providers.OpenSearch.Aws`.

## What differs

| Provider | Scripts | Documents from JSON files | If a migration fails |
|----------|---------|---------------------------|----------------------|
| Aerospike | [Its own statements](aerospike/statements.html) | Yes | Changes stay |
| Cassandra | CQL | No | Changes stay |
| Couchbase | [SQL++ and its own statements](couchbase/statements.html) | Yes | Changes stay |
| DynamoDB | [Its own statements and PartiQL](dynamodb/statements.html) | Yes | Changes stay |
| MongoDB | [Its own statements](mongodb/statements.html) | Yes | Changes stay |
| MySQL | SQL | No | Changes stay |
| OpenSearch | [Its own statements](opensearch/statements.html) | No | Changes stay |
| PostgreSQL | SQL | No | A resource migration is rolled back |
| [CockroachDB and YugabyteDB](postgresql.html#cockroachdb-and-yugabytedb) | SQL | No | Changes stay |
| SQL Server | SQL | No | A resource migration is rolled back |
| SQLite | SQL | No | A resource migration is rolled back |

- **Changes stay** means that the next run stops with `MigrationInterruptedException`, so that nothing is applied twice by accident. See [Troubleshooting](troubleshooting.html#symptom-migrationinterruptedexception).
- **The lock works the same everywhere.** The runner renews it until its migrations finish, however long they take. See [Locking](locking.html).

## Pages for each provider

Every provider has the same pages:

- **Introduction:** install the package, register it, write a first migration, and run it.
- **Resource migrations:** folders, scripts, seed documents, and undo scripts.
- **Statements:** every statement that a script can use. MySQL, PostgreSQL, SQL Server, and SQLite use plain SQL, and Cassandra uses plain CQL, so they don't have this page.
- **Squash:** replace a long history with one migration.
- **Reference:** options, configuration keys, the standalone runner, the lock, the ledger, and failures.

## More than one provider

One application can use several providers. See [Multi-provider hosts](multi-provider-hosts.html). To write a provider for another database, see [Extending the Library](advanced.html).
