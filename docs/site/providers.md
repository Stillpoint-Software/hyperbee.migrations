---
layout: default
title: Providers
nav_label: Compare Providers
description: "Compare the Hyperbee.Migrations providers for Aerospike, Couchbase, MongoDB, OpenSearch, PostgreSQL, and SQLite, and find the pages for yours."
section: Providers
nav_order: 0
---

# Providers

A provider connects Hyperbee.Migrations to one database. It keeps the ledger and the lock in that database, and it runs scripts in that database's language. Migration classes, versions, profiles, and schedules work the same with every provider.

## Packages

| Provider | Package | Runner to resolve |
|----------|---------|-------------------|
| [Aerospike](aerospike.html) | `Hyperbee.Migrations.Providers.Aerospike` | `AerospikeMigrationRunner` |
| [Couchbase](couchbase.html) | `Hyperbee.Migrations.Providers.Couchbase` | `CouchbaseMigrationRunner` |
| [MongoDB](mongodb.html) | `Hyperbee.Migrations.Providers.MongoDB` | `MongoDBMigrationRunner` |
| [OpenSearch](opensearch.html) | `Hyperbee.Migrations.Providers.OpenSearch` | `OpenSearchMigrationRunner` |
| [PostgreSQL](postgresql.html) | `Hyperbee.Migrations.Providers.Postgres` | `PostgresMigrationRunner` |
| [SQLite](sqlite.html) | `Hyperbee.Migrations.Providers.Sqlite` | `SqliteMigrationRunner` |

Each package brings the core library with it. For OpenSearch on AWS, also add `Hyperbee.Migrations.Providers.OpenSearch.Aws`.

## What differs

| Provider | Scripts | Documents from JSON files | If a migration fails | Lock during a long run |
|----------|---------|---------------------------|----------------------|------------------------|
| Aerospike | [Its own statements](aerospike/statements.html) | Yes | Changes stay | Renewed |
| Couchbase | [SQL++ and its own statements](couchbase/statements.html) | Yes | Changes stay | Renewed |
| MongoDB | [Its own statements](mongodb/statements.html) | Yes | Changes stay | Not renewed |
| OpenSearch | [Its own statements](opensearch/statements.html) | No | Changes stay | Renewed |
| PostgreSQL | SQL | No | A resource migration is rolled back | Not renewed |
| SQLite | SQL | No | A resource migration is rolled back | Not renewed |

- **Changes stay** means that the next run stops with `MigrationInterruptedException`, so that nothing is applied twice by accident. See [Troubleshooting](troubleshooting.html#symptom-migrationinterruptedexception).
- **Not renewed** means that the lock expires after `LockMaxLifetime`, which is 1 hour by default. Set it longer than your longest run.

## Pages for each provider

Every provider has the same pages:

- **Introduction:** install the package, register it, write a first migration, and run it.
- **Resource migrations:** folders, scripts, seed documents, and undo scripts.
- **Statements:** every statement that a script can use. PostgreSQL and SQLite use plain SQL, so they don't have this page.
- **Squash:** replace a long history with one migration.
- **Reference:** options, configuration keys, the standalone runner, the lock, the ledger, and failures.

## More than one provider

One application can use several providers. See [Multi-provider hosts](multi-provider-hosts.html). To write a provider for another database, see [Extending the Library](advanced.html).
