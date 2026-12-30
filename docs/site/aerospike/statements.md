---
layout: default
title: Aerospike statements
nav_label: Statements
description: "Every statement that a Aerospike migration script can contain, with syntax and examples."
parent: Aerospike Provider
nav_order: 2
---

# Aerospike statements

An Aerospike script contains these statements. For anything else, use a [code migration](../aerospike.html#write-a-code-migration).

| Statement | What it does |
|-----------|--------------|
| [`CREATE INDEX`](#create-index) | Creates a secondary index. |
| [`DROP INDEX`](#drop-index) | Deletes a secondary index. |
| [`CREATE SET`](#create-set) | Writes a log message only. |
| [`INSERT INTO` and `DELETE FROM`](#insert-into-and-delete-from) | Write a log message only. |

See [how to write and run scripts](resource-migrations.html#write-the-scripts) for comments, quoting, and the file format.

## CREATE INDEX

```
CREATE INDEX [IF NOT EXISTS] [RECREATE] [WAIT] <name> ON <namespace>.<set> (<bin>) [STRING | NUMERIC | GEO2DSPHERE]
```

Creates a secondary index on one bin. The type is `STRING` if you leave it out.

```sql
CREATE INDEX WAIT idx_users_email ON test.users (email) STRING;
CREATE INDEX WAIT idx_users_age ON test.users (age) NUMERIC;
CREATE INDEX WAIT idx_stores_location ON test.stores (location) GEO2DSPHERE;
```

| Flag | Meaning |
|------|---------|
| `IF NOT EXISTS` | Accepted, but changes nothing. The statement always skips an index that exists. |
| `RECREATE` | Deletes an existing index with this name first. Use it to change the bin or the type. |
| `WAIT` | Waits until the index is ready. Without it, Aerospike builds the index in the background. |

If you use more than one flag, keep them in this order:

```sql
CREATE INDEX RECREATE WAIT idx_users_age ON test.users (age) STRING;
```

## DROP INDEX

```
DROP INDEX <namespace> <name>
```

Deletes a secondary index. It does nothing if the index doesn't exist. As in AQL, there is a space between the namespace and the name, not a dot.

```sql
DROP INDEX test idx_users_age;
```

## CREATE SET

```
CREATE SET <namespace>.<set>
```

**Doesn't create anything.** Aerospike creates a set with its first record. The provider only writes a log message, so you can use the statement to note which migration introduced a set.

```sql
CREATE SET test.audit_log;
```

## INSERT INTO and DELETE FROM

```
INSERT INTO <namespace>.<set> ...
DELETE FROM <namespace>.<set> ...
```

**These don't change any records.** The provider only writes a log message. To add records, use [seed documents](resource-migrations.html#seed-documents). To delete records, use a [code migration](../aerospike.html#write-a-code-migration).
