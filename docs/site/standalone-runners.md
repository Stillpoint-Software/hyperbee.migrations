---
layout: default
title: Standalone Runners
description: "Run migrations as a separate deployment step: settings file, command-line flags, exit codes, and Docker."
section: Running migrations
nav_order: 2
---

# Standalone Runners

A standalone runner is a console application that loads your compiled migrations and runs them. The repository has one for
every provider, in the [`runners`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners) folder. They aren't
on NuGet, so build the one that you need or use its Dockerfile.

## Settings

All standalone runners share the same `appsettings.json` structure:

```json
{
  "Migrations": {
    "FromPaths": ["path/to/migrations.dll"],
    "FromAssemblies": [],
    "Lock": {
      "Enabled": true,
      "Name": "migration_lock",
      "MaxLifetime": 3600
    }
  }
}
```

`MaxLifetime` is how many seconds the lock of a crashed runner blocks the next one. It
applies to Cassandra, DynamoDB, MongoDB, MySQL, PostgreSQL, SQL Server, and SQLite.

### Assembly Discovery

Migrations are discovered from multiple sources, and all sources are merged:

- **FromPaths** -- loads DLLs by file path. Useful when migration assemblies are
  deployed alongside the runner.
- **FromAssemblies** -- loads by assembly name. Useful when assemblies are already
  on the probing path.
- **options.Assemblies** -- adds assemblies directly in code during DI registration.

## Command line

### Shared Flags (All Runners)

| Flag | Long Form | Description |
|------|-----------|-------------|
| `-f` | `--file` | Migration assembly paths (repeatable) |
| `-a` | `--assembly` | Migration assembly names (repeatable) |
| `-p` | `--profile` | Active profiles |
| `-cs` | `--connection` | Database connection string |

### Provider-Specific Flags

| Flag | Long Form | Provider | Description |
|------|-----------|----------|-------------|
| `-n` | `--namespace` | Aerospike | Namespace |
| `-s` | `--set` | Aerospike | Migration set |
| `-b` | `--bucket` | Couchbase | Bucket name |
| `-s` | `--scope` | Couchbase | Scope name |
| `-c` | `--collection` | Couchbase | Collection name |
| `-usr` | `--user` | Couchbase | Username |
| `-pwd` | `--password` | Couchbase | Password |
| `-d` | `--database` | MongoDB | Database name |
| `-v` | `--collection` | MongoDB | Collection name |
| `-s` | `--schema` | Postgres, SQL Server | Schema name |
| `-k` | `--keyspace` | Cassandra | Keyspace of the ledger and the lock |
| `-t` | `--table` | Cassandra, DynamoDB, Postgres, MySQL, SQL Server, SQLite | Table name |
| `-u` | `--user` | OpenSearch | Username |
| | `--password` | OpenSearch | Password |
| | `--auth-mode` | OpenSearch | How to sign in |
| | `--ledger`, `--lock` | OpenSearch | Ledger index and lock index |

**Note:** The `-s` flag has different meanings per provider. The OpenSearch runner has more flags than this table shows. For the settings file and flags of each runner, see the reference page of [your provider](providers.html).

## Exit Codes

The Cassandra, DynamoDB, MySQL, SQL Server, and SQLite runners exit with code 1 when a migration fails or the
configuration is unusable. The other runners log the failure and still exit with 0, so a
pipeline that uses one of them has to check its log.

## Docker

Each runner includes a Dockerfile for containerized execution:

```bash
docker build -t my-migrations -f runners/Hyperbee.MigrationRunner.Postgres/Dockerfile .
docker run -e "Postgresql__ConnectionString=..." my-migrations
```

Environment variables override `appsettings.json` using the standard .NET
double-underscore convention. For example, `Migrations__Lock__Enabled=true`
overrides the `Lock.Enabled` setting in configuration.
