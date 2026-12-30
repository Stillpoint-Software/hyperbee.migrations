---
layout: default
title: Couchbase statements
nav_label: Statements
description: "Every statement that a Couchbase migration script can contain, with syntax and examples."
parent: Couchbase Provider
nav_order: 2
---

# Couchbase statements

A Couchbase script contains these statements. For anything else, use a [code migration](../couchbase.html#write-a-code-migration).

| Statement | What it does |
|-----------|--------------|
| [`CREATE BUCKET`](#create-bucket) | Creates a bucket. |
| [`CREATE SCOPE`](#create-scope), [`DROP SCOPE`](#drop-scope) | Creates or deletes a scope. |
| [`CREATE COLLECTION`](#create-collection), [`DROP COLLECTION`](#drop-collection) | Creates or deletes a collection. |
| [`CREATE INDEX`](#create-index), [`CREATE PRIMARY INDEX`](#create-primary-index) | Creates an index. |
| [`BUILD INDEX`](#build-index) | Builds deferred indexes. |
| [`UPDATE`](#update) | Changes documents. |

There is no `DROP INDEX`. Use a code migration to delete an index.

See [how to write and run scripts](resource-migrations.html#write-the-scripts) for comments, quoting, and the file format.

## CREATE BUCKET

```
CREATE BUCKET <bucket> [TYPE COUCHBASE | EPHEMERAL | MEMCACHED] [RAMQUOTA <mb>] [FLUSH ENABLED] [REPLICAS <count>]
```

Creates a bucket, and waits until it is ready. It does nothing if the bucket exists.

```sql
CREATE BUCKET `app` TYPE COUCHBASE RAMQUOTA 512 REPLICAS 1;
```

| Option | Default |
|--------|---------|
| `TYPE` | `COUCHBASE` |
| `RAMQUOTA` | 256 MB |
| `FLUSH ENABLED` | off |
| `REPLICAS` | 0 |

Keep the options in this order.

## CREATE SCOPE

```
CREATE SCOPE <bucket>.<scope> [IF NOT EXISTS]
```

```sql
CREATE SCOPE `app`.`sales` IF NOT EXISTS;
```

Couchbase returns an error if the scope exists, unless you add `IF NOT EXISTS` after the name. Before you use the new scope, [wait a moment](resource-migrations.html#create-a-scope-and-its-collections).

## DROP SCOPE

```
DROP SCOPE <bucket>.<scope> [IF EXISTS]
```

Deletes a scope, its collections, and their documents.

```sql
DROP SCOPE `app`.`sales` IF EXISTS;
```

## CREATE COLLECTION

```
CREATE COLLECTION <bucket>.<scope>.<collection> [IF NOT EXISTS]
```

```sql
CREATE COLLECTION `app`.`sales`.`orders` IF NOT EXISTS;
```

## DROP COLLECTION

```
DROP COLLECTION <bucket>.<scope>.<collection> [IF EXISTS]
```

Deletes a collection and its documents.

```sql
DROP COLLECTION `app`.`sales`.`orders` IF EXISTS;
```

## CREATE INDEX

```
CREATE INDEX <name> ON <keyspace> (<keys>) [WHERE <condition>] [USING GSI] [WITH <options>]
```

A keyspace is a bucket, or `bucket.scope.collection`. The provider sends the statement to Couchbase as you wrote it, so everything after the keyspace can be any valid SQL++.

```sql
CREATE INDEX idx_users_email ON `app` (email) WHERE type = 'user';
```

- It waits until the index is ready, unless the statement has `defer_build`.
- **It does nothing if the bucket has an index with this name**, also in another collection. Give each index in a bucket its own name.

## CREATE PRIMARY INDEX

```
CREATE PRIMARY INDEX [<name>] ON <keyspace> [USING GSI] [WITH <options>]
```

```sql
CREATE PRIMARY INDEX idx_orders_primary ON `app`.`sales`.`orders`;
```

Name the index. Without a name, a repeated run fails, because the provider can't check whether the index exists.

## BUILD INDEX

```
BUILD INDEX ON <keyspace> (<index>[, <index>...])
```

Builds indexes that were created with `defer_build`. This is faster than building them one at a time.

```sql
CREATE INDEX idx_products_name ON `app` (name) WITH {'defer_build': true};
CREATE INDEX idx_products_price ON `app` (price) WITH {'defer_build': true};
BUILD INDEX ON `app` (idx_products_name, idx_products_price);
```

The statement returns before the indexes are ready. If a later step needs them, create the indexes without `defer_build`.

## UPDATE

```
UPDATE <keyspace> SET ... [WHERE ...]
```

Changes documents. The provider sends the statement to Couchbase as you wrote it.

```sql
UPDATE `app` SET status = 'active' WHERE type = 'user' AND status IS MISSING;
```

## DROP BUCKET

**Don't use `DROP BUCKET` in the current release.** The provider accepts the statement, but it doesn't delete an existing bucket. Delete a bucket from a code migration, with `cluster.Buckets.DropBucketAsync`.
