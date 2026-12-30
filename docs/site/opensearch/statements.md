---
layout: default
title: OpenSearch statements
nav_label: Statements
description: "Every statement that a OpenSearch migration script can contain, with syntax and examples."
parent: OpenSearch Provider
nav_order: 2
---

# OpenSearch statements

An OpenSearch script contains these statements. For anything else, use a [code migration](../opensearch.html#write-a-code-migration).

| To change | Statements |
|-----------|------------|
| Indices | [`CREATE INDEX`](#create-index), [`DROP INDEX`](#drop-index), [`UPDATE MAPPING`](#update-mapping), [`UPDATE SETTINGS`](#update-settings), [`REFRESH`](#refresh) |
| Aliases | [`ALIAS ADD`](#alias-add), [`ALIAS REMOVE`](#alias-remove), [`ALIAS SWAP`](#alias-swap) |
| Data in an index | [`REINDEX`](#reindex), [`MIGRATE INDEX`](#migrate-index) |
| Templates | [`CREATE COMPONENT`](#create-component), [`DROP COMPONENT`](#drop-component), [`CREATE TEMPLATE`](#create-template), [`DROP TEMPLATE`](#drop-template) |
| Ingest pipelines | [`CREATE PIPELINE`](#create-pipeline), [`DROP PIPELINE`](#drop-pipeline) |
| ISM policies | [`CREATE POLICY`](#create-policy), [`APPLY POLICY`](#apply-policy), [`DETACH POLICY`](#detach-policy), [`DROP POLICY`](#drop-policy) |
| Order and conditions | [`WAIT FOR`](#wait-for), [`WAIT UNTIL TASK`](#wait-until-task), [`WHEN VERSION`](#when-version), [`NO WAIT`](#no-wait) |

See [how to write and run scripts](resource-migrations.html#write-the-scripts) for comments, quoting, and the file format, and [JSON bodies](resource-migrations.html#add-json-bodies) for the three forms of `WITH BODY`. A time is a whole number with `s`, `m`, or `h`, such as `30s`.

## Indices

### CREATE INDEX

```
CREATE INDEX <name> [IF NOT EXISTS] [WITH BODY <body>] [NO WAIT[("<reason>")]]
```

```sql
CREATE INDEX users-v1 IF NOT EXISTS WITH BODY {
  "settings": { "number_of_shards": 1, "number_of_replicas": 1 },
  "mappings": {
    "properties": {
      "name":  { "type": "text" },
      "email": { "type": "keyword" }
    }
  }
};
```

The provider adds `"dynamic": "strict"` to the mappings, so OpenSearch refuses documents with unknown fields. To change that, set `mappings.dynamic` yourself.

### DROP INDEX

```
DROP INDEX <name> [IF EXISTS]
```

```sql
DROP INDEX users-v1 IF EXISTS;
```

### UPDATE MAPPING

```
UPDATE MAPPING ON <index> [WITH BODY <body>]
```

Adds fields to an index.

```sql
UPDATE MAPPING ON users-v1 WITH BODY {
  "properties": { "verified_at": { "type": "date" } }
};
```

**Documents that are already in the index don't change.** To apply a new mapping to them, use [`MIGRATE INDEX`](#migrate-index). The [template propagation FAQ](../opensearch-template-propagation-faq.html) explains why.

### UPDATE SETTINGS

```
UPDATE SETTINGS ON <index> [CLOSE] [WITH BODY <body>] [NO WAIT[("<reason>")]]
```

```sql
UPDATE SETTINGS ON users-v1 WITH BODY { "index": { "refresh_interval": "5s" } };
```

Some settings, such as analyzers, can change only while the index is closed. Add `CLOSE` for those. The provider closes the index, changes the settings, and opens it again, also if the change fails. **The index is not available in between.**

```sql
UPDATE SETTINGS ON users-v1 CLOSE WITH BODY {
  "index": { "analysis": { "analyzer": { "default": { "type": "standard" } } } }
};
```

### REFRESH

```
REFRESH <index>
```

Makes recent changes visible to searches.

```sql
REFRESH users-v1;
```

## Aliases

### ALIAS ADD

```
ALIAS ADD <alias> ON <index>
```

```sql
ALIAS ADD users ON users-v1;
```

### ALIAS REMOVE

```
ALIAS REMOVE <alias> ON <index>
```

```sql
ALIAS REMOVE users ON users-v1;
```

### ALIAS SWAP

```
ALIAS SWAP <alias> FROM <old> TO <new> [NO WAIT[("<reason>")]]
```

Moves an alias to another index in one step. The alias always points to exactly one of them. It fails, and changes nothing, if the alias isn't on the old index.

```sql
ALIAS SWAP users FROM users-v1 TO users-v2;
```

## Move data to a new index

### REINDEX

```
REINDEX [UNSAFE[("<reason>")]] FROM <source> TO <target> [WITH BODY <body>] [NO WAIT[("<reason>")]]
```

Copies documents to an index that exists.

```sql
REINDEX FROM users-v1 TO users-v2;
```

Add a body to copy only some documents:

```sql
REINDEX FROM users-v1 TO users-v2 WITH BODY {
  "source": { "query": { "term": { "active": true } } }
};
```

The copy doesn't overwrite documents that are already in the target, so a repeated run is safe. To overwrite them, use `UNSAFE` and say why:

```sql
REINDEX UNSAFE("the target is rebuilt on every run") FROM users-v1 TO users-v2;
```

### MIGRATE INDEX

```
MIGRATE INDEX <old> TO <new>
    [WITH TEMPLATE <template> | WITH BODY <body>]
    [VIA ALIAS <alias>]
    [TIMEOUT <time>]
```

Applies a new mapping or new settings to existing data. It creates the new index, copies the documents, and moves the alias:

```sql
MIGRATE INDEX users-v1 TO users-v2 WITH BODY {
  "mappings": {
    "properties": {
      "name":     { "type": "text" },
      "email":    { "type": "keyword" },
      "verified": { "type": "boolean" }
    }
  }
} VIA ALIAS users TIMEOUT 5m;
```

- `WITH TEMPLATE` takes the body from an index template in the cluster.
- Without `VIA ALIAS`, the alias doesn't move. Use [`ALIAS SWAP`](#alias-swap) when you are ready.
- It doesn't delete the old index.
- It stops at the first step that fails.

## Templates

### CREATE COMPONENT

```
CREATE COMPONENT <name> [WITH BODY <body>]
```

Creates or replaces a component template, which index templates can share.

```sql
CREATE COMPONENT common-mappings WITH BODY {
  "template": { "mappings": { "properties": { "created": { "type": "date" } } } }
};
```

### DROP COMPONENT

```
DROP COMPONENT <name> [IF EXISTS]
```

It fails if an index template still uses the component. Drop that template first.

```sql
DROP COMPONENT common-mappings IF EXISTS;
```

### CREATE TEMPLATE

```
CREATE TEMPLATE <name> [WITH BODY <body>]
```

Creates or replaces an index template. It affects only indices that are created later. Create the components in `composed_of` first.

```sql
CREATE TEMPLATE logs WITH BODY {
  "index_patterns": ["logs-*"],
  "composed_of": ["common-mappings"],
  "template": { "settings": { "number_of_shards": 3 } }
};
```

### DROP TEMPLATE

```
DROP TEMPLATE <name> [IF EXISTS]
```

```sql
DROP TEMPLATE logs IF EXISTS;
```

## Ingest pipelines

### CREATE PIPELINE

```
CREATE PIPELINE <id> WITH BODY <body>
```

Creates or replaces an ingest pipeline. Create it before an index that names it in `default_pipeline` receives documents.

```sql
CREATE PIPELINE stamp WITH BODY {
  "processors": [ { "set": { "field": "indexed_at", "value": "{{_ingest.timestamp}}" } } ]
};
```

### DROP PIPELINE

```
DROP PIPELINE <id> [IF EXISTS]
```

```sql
DROP PIPELINE stamp IF EXISTS;
```

## ISM policies

Index State Management (ISM) moves indices through stages, such as hot, warm, and delete. Choose how to attach a policy by when the indices are created:

| Indices | How to attach the policy | Sample |
|---------|--------------------------|--------|
| Created later | Put `ism_template` in the body of the policy. | `9000` |
| Already there, once | `APPLY POLICY` in a normal migration. | `4000` |
| Already there, whenever the policy changes | `APPLY POLICY` in a migration with `journal: false`, which runs every time. | `9001` |

Older Amazon domains may ignore `ism_template`. Use `APPLY POLICY` there.

### CREATE POLICY

```
CREATE POLICY <id> [WITH BODY <body>]
```

Creates or replaces a policy.

```sql
CREATE POLICY logs-lifecycle WITH BODY @bodies/logs-lifecycle.json;
```

### APPLY POLICY

```
APPLY POLICY <id> TO <pattern> [NO WAIT[("<reason>")]]
```

Attaches a policy to the indices that match now. It fails if none match.

```sql
APPLY POLICY logs-lifecycle TO logs-*;
```

### DETACH POLICY

```
DETACH POLICY FROM INDEX <pattern> [NO WAIT[("<reason>")]]
```

Removes the policy from the indices that match. It does nothing if none match, but it fails if a matching index has no policy.

```sql
DETACH POLICY FROM INDEX logs-*;
```

### DROP POLICY

```
DROP POLICY <id> [IF EXISTS]
```

It fails if an index still uses the policy. Detach it first.

```sql
DROP POLICY logs-lifecycle IF EXISTS;
```

## Order and conditions

### WAIT FOR

```
WAIT FOR <GREEN | YELLOW> [ON <index>] [TIMEOUT <time>]
```

Waits until the cluster, or one index, is healthy.

```sql
WAIT FOR YELLOW ON users-v1 TIMEOUT 30s;
```

### WAIT UNTIL TASK

```
WAIT UNTIL TASK <id> COMPLETE [TIMEOUT <time>]
```

Waits for a task in the cluster, such as a long reindex. Put the id in backticks, because it contains a colon.

```sql
WAIT UNTIL TASK `r1A2B3C4D:42` COMPLETE TIMEOUT 10m;
```

### WHEN VERSION

```
WHEN VERSION <operator> '<version>' <statement>
```

Runs the statement only on some versions of OpenSearch. The operators are `=`, `!=`, `<`, `<=`, `>`, and `>=`. A version is `2.10` or `2.10.1`, without a suffix.

```sql
WHEN VERSION >= '2.10' CREATE INDEX events IF NOT EXISTS;
```

### NO WAIT

By default, the provider [waits for the cluster](reference.html#wait-mode) after some statements. To skip that for one statement, put `NO WAIT` at the end:

```sql
CREATE INDEX archive NO WAIT("nothing reads this index yet");
```

The reason goes to the log. You can leave it out, here and after `UNSAFE`, unless [`RequireUnsafeJustification`](reference.html#options) is on. [`WithProductionDefaults()`](reference.html#production-defaults) turns it on.
