---
layout: default
title: DynamoDB statements
nav_label: Statements
description: "Every statement that a DynamoDB migration script can contain, with syntax and examples."
parent: DynamoDB Provider
nav_order: 2
---

# DynamoDB statements

A DynamoDB script contains these statements. For logic around them, use a [code migration](../dynamodb.html#write-a-code-migration).

| Statement | What it does |
|-----------|--------------|
| [`CREATE TABLE`](#create-table) | Creates a table. |
| [`UPDATE TABLE`](#update-table) | Changes a table, or adds or removes an index. |
| [`UPDATE TIME TO LIVE`](#update-time-to-live) | Turns the expiry of items on or off. |
| [`DROP TABLE`](#drop-table) | Deletes a table and its items. |
| [`INSERT`, `UPDATE`, and `DELETE`](#insert-update-and-delete) | Change items, in PartiQL. |

These rules apply to every table statement:

- **The JSON holds the parameters of the AWS API call.** A misspelled one stops the migration. Leave out `TableName`, because the statement names the table.
- **The statement waits until DynamoDB has finished it.** Building an index on a large table can take hours.
- **A statement whose work is done is passed over**, such as a table that already exists or is already gone.

See [how to write and run scripts](resource-migrations.html#write-the-scripts) for comments and the file format.

## CREATE TABLE

```
CREATE TABLE <table> { <parameters of CreateTable> }
```

Creates a table, with the parameters of [CreateTable](https://docs.aws.amazon.com/amazondynamodb/latest/APIReference/API_CreateTable.html).

```sql
CREATE TABLE users {
  "AttributeDefinitions": [{ "AttributeName": "id", "AttributeType": "S" }],
  "KeySchema": [{ "AttributeName": "id", "KeyType": "HASH" }],
  "BillingMode": "PAY_PER_REQUEST"
};
```

It does nothing if the table exists, and doesn't compare that table with yours.

## UPDATE TABLE

```
UPDATE TABLE <table> { <parameters of UpdateTable> }
```

Changes a table, with the parameters of [UpdateTable](https://docs.aws.amazon.com/amazondynamodb/latest/APIReference/API_UpdateTable.html).

```sql
UPDATE TABLE users {
  "AttributeDefinitions": [{ "AttributeName": "email", "AttributeType": "S" }],
  "GlobalSecondaryIndexUpdates": [{
    "Create": {
      "IndexName": "by_email",
      "KeySchema": [{ "AttributeName": "email", "KeyType": "HASH" }],
      "Projection": { "ProjectionType": "ALL" }
    }
  }]
};
```

- DynamoDB makes one index change at a time, so write one `UPDATE TABLE` for each index that you add or remove.
- An index that already exists, or is already gone, is passed over.

## UPDATE TIME TO LIVE

```
UPDATE TIME TO LIVE <table> { "AttributeName": <attribute>, "Enabled": <true or false> }
```

Sets the attribute that says when DynamoDB deletes an item, with the parameters of [UpdateTimeToLive](https://docs.aws.amazon.com/amazondynamodb/latest/APIReference/API_UpdateTimeToLive.html).

```sql
UPDATE TIME TO LIVE users { "AttributeName": "expires_on", "Enabled": true };
```

It does nothing if the setting is already the same.

## DROP TABLE

```
DROP TABLE <table>
```

Deletes the table, its items, and its indexes. It does nothing if the table doesn't exist.

```sql
DROP TABLE old_users;
```

## INSERT, UPDATE, and DELETE

Change items with [PartiQL](https://docs.aws.amazon.com/amazondynamodb/latest/developerguide/ql-reference.html). The provider sends these statements as they are.

```sql
INSERT INTO "users" VALUE { 'id': '1', 'email': 'admin@example.com' };
UPDATE "users" SET email = 'root@example.com' WHERE id = '1';
DELETE FROM "users" WHERE id = '1';
```

- An `INSERT` fails if the item exists. For items that a second run may write again, use [seed documents](resource-migrations.html#seed-documents).
- An `UPDATE` or a `DELETE` changes one item, and needs its whole key.
