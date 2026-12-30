---
layout: default
title: MongoDB statements
nav_label: Statements
description: "Every statement that a MongoDB migration script can contain, with syntax and examples."
parent: MongoDB Provider
nav_order: 2
---

# MongoDB statements

A MongoDB script contains these statements. `RUN COMMAND` covers what the others don't. For logic around the statements, use a [code migration](../mongodb.html#write-a-code-migration).

| Statement | What it does |
|-----------|--------------|
| [`CREATE COLLECTION`](#create-collection) | Creates a collection. |
| [`DROP COLLECTION`](#drop-collection) | Deletes a collection and its documents. |
| [`CREATE INDEX`](#create-index) | Creates an index, which can be unique. |
| [`DROP INDEX`](#drop-index) | Deletes an index. |
| [`RUN COMMAND`](#run-command) | Runs any database command. |
| [`INSERT INTO`](#insert-into) | Writes a log message only. |

See [how to write and run scripts](resource-migrations.html#write-the-scripts) for comments, quoting, and the file format.

## CREATE COLLECTION

```
CREATE COLLECTION <database>.<collection>
```

Creates a collection with the default settings. It does nothing if the collection exists.

```sql
CREATE COLLECTION app.orders;
```

For a validator, a view, a capped collection, or a time series, use [`RUN COMMAND`](#run-command).

## DROP COLLECTION

```
DROP COLLECTION <database>.<collection>
```

Deletes the collection, its documents, and its indexes. It does nothing if the collection doesn't exist.

```sql
DROP COLLECTION app.orders_old;
```

## CREATE INDEX

```
CREATE [UNIQUE] INDEX <name> ON <database>.<collection> (<field>[, <field>...])
```

Creates an index on one or more fields, in ascending order.

```sql
CREATE INDEX idx_orders_customer ON app.orders (customerId, createdDate);
CREATE UNIQUE INDEX idx_users_email ON app.users (email);
```

- It does nothing if the same index exists. If an index with that name has other fields or options, MongoDB returns an error.
- Put a nested field in backticks: `` (`address.city`) ``.
- For descending, text, partial, or TTL indexes, use [`RUN COMMAND`](#run-command).

## DROP INDEX

```
DROP INDEX <name> ON <database>.<collection>
```

Deletes an index. MongoDB returns an error if the index doesn't exist.

```sql
DROP INDEX idx_orders_customer ON app.orders;
```

## RUN COMMAND

```
RUN COMMAND ON <database> { <command> }
```

Sends a [database command](https://www.mongodb.com/docs/manual/reference/command/) as you write it, in MongoDB Extended JSON.

```sql
RUN COMMAND ON app { "create": "log", "capped": true, "size": 1048576 };
RUN COMMAND ON app { "createIndexes": "sessions", "indexes": [
  { "key": { "createdDate": 1 }, "name": "idx_sessions_ttl", "expireAfterSeconds": 3600 }
] };
```

A `create` command does nothing if the collection exists, and logs a warning. It doesn't compare the options.

## INSERT INTO

```
INSERT INTO <database>.<collection>
```

**Doesn't insert anything.** The provider only writes a log message. To add documents, use [seed documents](resource-migrations.html#seed-documents).
