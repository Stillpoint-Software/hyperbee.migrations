---
layout: default
title: Locking
description: "How the migration lock stops two runners from migrating the same database, what happens when it is taken, and how long it lasts."
section: Running migrations
nav_order: 4
---

# Locking

The lock stops two runners from changing the same database at the same time, for example when several instances of an
application start together. It is on by default, and it is kept in the database that you migrate.

## What happens on a run

1. The runner takes the lock before it runs anything.
2. If another runner holds the lock, `RunAsync` logs a warning and returns. **It doesn't wait, and it doesn't throw.**
3. When the run ends, also with an error, the runner releases the lock.

So an application can continue while another instance is still migrating. If it must not start on an old schema, check for
that separately.

## How long it lasts

The runner renews the lock until its migrations finish, even if that takes days. No other runner starts in that time.

If a runner crashes, its lock expires, so that it doesn't block the next one forever. These options set how long that takes:

| Provider | Option | Default |
|----------|--------|---------|
| Aerospike | `LockExpireInterval` | 60 seconds |
| Couchbase | `LockExpireInterval` | 5 minutes |
| Cassandra, DynamoDB, MongoDB, MySQL, PostgreSQL, SQL Server, SQLite | `LockMaxLifetime` | 1 hour |
| OpenSearch | `LockStaleAfter` | 60 seconds |

They don't limit how long migrations may take. Cassandra, DynamoDB, MongoDB, MySQL, PostgreSQL, SQL Server, and SQLite renew the lock at a third of `LockMaxLifetime`, and at least once an hour.

- **A migration that hangs keeps the lock** until you stop its process.
- **`LockMaxLifetime` has no effect on Aerospike, Couchbase, and OpenSearch.** It is marked obsolete there, so remove it from your settings.
- **Couchbase needs a `LockName`.** It has no default.

To release a lock by hand, see [Troubleshooting](troubleshooting.html#symptom-migrationlockunavailableexception).

## Turn it off

Turn locking off only for tests that own their database:

```csharp
options.LockingEnabled = false;
```

## Options by provider

| Option              | Aerospike | Cassandra | Couchbase | DynamoDB | MongoDB | MySQL | OpenSearch | PostgreSQL | SQL Server | SQLite |
|---------------------|-----------|-----------|-----------|----------|---------|-------|------------|------------|------------|--------|
| LockName            | Yes       | Yes       | Yes       | Yes      | Yes     | Yes   | Yes        | Yes        | Yes        | Yes    |
| LockMaxLifetime     | No        | Yes       | No        | Yes      | Yes     | Yes   | No         | Yes        | Yes        | Yes    |
| LockExpireInterval  | Yes       | No        | Yes       | No       | No      | No    | No         | No         | No         | No     |
| LockRenewInterval   | Yes       | No        | Yes       | No       | No      | No    | Yes        | No         | No         | No     |
| LockStaleAfter      | No        | No        | No        | No       | No      | No    | Yes        | No         | No         | No     |

For the defaults, see the reference page for [Aerospike](aerospike/reference.html), [Cassandra](cassandra/reference.html), [Couchbase](couchbase/reference.html), [DynamoDB](dynamodb/reference.html),
[MongoDB](mongodb/reference.html), [MySQL](mysql/reference.html), [OpenSearch](opensearch/reference.html), [PostgreSQL](postgresql/reference.html), [SQL Server](sqlserver/reference.html), or
[SQLite](sqlite/reference.html).
