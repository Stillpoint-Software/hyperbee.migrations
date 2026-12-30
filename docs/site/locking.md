---
layout: default
title: Locking
description: "How the migration lock stops two runners from migrating the same database, what happens when it is taken, and how to choose its lifetime."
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

## Choose a lifetime

Every lock has a maximum lifetime, so that a runner that crashed doesn't block the next one forever. The default is one hour:

```csharp
options.LockMaxLifetime = TimeSpan.FromHours( 4 );
```

- **PostgreSQL, MongoDB, and SQLite don't renew the lock.** Set `LockMaxLifetime` longer than your longest run. If it
  expires early, a second runner can start before the first one finishes.
- **Aerospike, Couchbase, and OpenSearch renew it** while the runner works, until `LockMaxLifetime`. After a crash, the
  lock expires sooner.
- **Couchbase needs a `LockName`.** It has no default.

To release a lock by hand, see [Troubleshooting](troubleshooting.html#symptom-migrationlockunavailableexception).

## Turn it off

Turn locking off only for tests that own their database:

```csharp
options.LockingEnabled = false;
```

## Options by provider

| Option              | Aerospike | Couchbase | MongoDB | OpenSearch | PostgreSQL | SQLite |
|---------------------|-----------|-----------|---------|------------|------------|--------|
| LockName            | Yes       | Yes       | Yes     | Yes        | Yes        | Yes    |
| LockMaxLifetime     | Yes       | Yes       | Yes     | Yes        | Yes        | Yes    |
| LockExpireInterval  | Yes       | Yes       | No      | No         | No         | No     |
| LockRenewInterval   | Yes       | Yes       | No      | Yes        | No         | No     |
| LockStaleAfter      | No        | No        | No      | Yes        | No         | No     |

Aerospike, Couchbase, and OpenSearch have additional lock options because their
lock implementations use renewal loops to extend the lock during long-running
migrations. OpenSearch additionally exposes `LockStaleAfter` for forensic
recovery from crashed runners (it uses a split lock index).

For the defaults, see the reference page for [Aerospike](aerospike/reference.html), [Couchbase](couchbase/reference.html),
[MongoDB](mongodb/reference.html), [OpenSearch](opensearch/reference.html), [PostgreSQL](postgresql/reference.html), or
[SQLite](sqlite/reference.html).
