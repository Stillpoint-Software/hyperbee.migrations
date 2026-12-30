---
layout: default
title: Couchbase resource migrations
nav_label: Resource migrations
description: "Run embedded Couchbase scripts as migrations: folders, project file, script format, seed documents, and undo scripts."
parent: Couchbase Provider
nav_order: 1
---

# Couchbase resource migrations

A resource migration runs scripts, and writes documents from JSON files, that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the Couchbase details.

## Folder and project file

Give each migration a folder named `{version}-{ClassName}`:

```
MyApp/
  Migrations/
    CreateUsers.cs
    AddOrders.cs
  Resources/
    1000-CreateUsers/
      statements.pql
      app/_default/         <- bucket/collection
        admin.json
    2000-AddOrders/
      statements.pql
      statements.down.pql
```

Embed the files:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\**\*.pql" />
  <EmbeddedResource Include="Resources\**\*.json" />
</ItemGroup>
```

Name the folder once per assembly. The value is the project's root namespace, plus `Resources`. Without it, the runner stops with `NotSupportedException`.

```csharp
using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "MyApp.Resources" )]
```

## Run scripts

`StatementsFromAsync` runs the files that you name, in that order. Include the extension, and use `/` for a subfolder:

```csharp
await runner.StatementsFromAsync( ["collections.pql", "indexes.pql"], cancellationToken );
```

## Write the scripts

Scripts use a part of SQL++ (N1QL), plus statements for buckets. [Couchbase statements](statements.html) lists them all.

```sql
-- Define the indexes first, then build them together.
CREATE INDEX idx_users_name ON `app` (name) WITH {'defer_build': true};
CREATE INDEX idx_users_created ON `app` (createdDate) WITH {'defer_build': true};
BUILD INDEX ON `app` (idx_users_name, idx_users_created);
```

- End each statement with `;`.
- Comments are `-- line`, `// line`, or `/* block */`.
- Keywords can be in upper or lower case.
- Put a name in backticks if it has other characters than letters, digits, `_`, and `$`.

### JSON form

Older projects use a file named `statements.json`, or one that ends in `.statements.json`. It still works, but use `.pql` for new migrations:

```json
{
  "statements": [
    { "statement": "CREATE INDEX idx_users_email ON `app` (email)" }
  ]
}
```

### Create a scope and its collections

Couchbase needs a moment before it can use a new scope or collection. If the next statement comes too soon, it fails with `Scope not found in CB datastore`. Put each step in its own file, and wait in between:

```sql
-- 1-scope.pql
CREATE SCOPE `app`.`sales` IF NOT EXISTS;
```

```sql
-- 2-collections.pql
CREATE COLLECTION `app`.`sales`.`orders` IF NOT EXISTS;
```

```sql
-- 3-indexes.pql
CREATE INDEX idx_orders_customer ON `app`.`sales`.`orders` (customerId);
```

```csharp
await runner.StatementsFromAsync( "1-scope.pql", cancellationToken );
await Task.Delay( TimeSpan.FromSeconds( 2 ), cancellationToken );

await runner.StatementsFromAsync( "2-collections.pql", cancellationToken );
await Task.Delay( TimeSpan.FromSeconds( 2 ), cancellationToken );

await runner.StatementsFromAsync( "3-indexes.pql", cancellationToken );
```

## Seed documents

Put the JSON files in a folder named for the bucket and the collection, and pass that path. `app/_default` is the default collection of the bucket `app`:

```csharp
await runner.DocumentsFromAsync( ["app/_default"], cancellationToken );
```

```json
{
  "id": "user::admin",
  "type": "user",
  "name": "Admin",
  "email": "admin@example.com"
}
```

- Each document needs an `id` field with a text value. It becomes the document key, and it also stays in the document. The file name is only a label.
- A file can hold one document, or an array of documents.
- An existing document with the same key is replaced.
- **The collection must be in the default scope.** For a collection in another scope, write the documents from a [code migration](../couchbase.html#write-a-code-migration).
- **A path without files is not an error.** If documents are missing after a run, check that the files are embedded.

## Undo a migration

Override `DownAsync`, and run a second script with the opposite statements:

```csharp
[Migration( 2000 )]
public class AddOrders( CouchbaseResourceRunner<AddOrders> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.down.pql", cancellationToken );
}
```

```sql
-- statements.down.pql
DROP COLLECTION `app`.`sales`.`orders`;
DROP SCOPE `app`.`sales`;
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. Only the OpenSearch provider reads a `rollback` field in a JSON file. To remove an index or documents, use the SDK from C#, because scripts have no `DROP INDEX`.

## Methods

`CouchbaseResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it does |
|--------|--------------|
| `StatementsFromAsync( name, cancellationToken )` | Runs one file. |
| `StatementsFromAsync( names, cancellationToken )` | Runs several files, in order. |
| `StatementsFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for the whole call. |
| `DocumentsFromAsync( path, cancellationToken )` | Writes the documents in one folder. |
| `DocumentsFromAsync( paths, cancellationToken )` | Writes the documents in several folders. |
| `DocumentsFromAsync( paths, timeout, cancellationToken )` | The same, with a time limit for the whole call. |

## See also

- [Couchbase statements](statements.html)
- [Couchbase reference](reference.html)
- [Squash Couchbase migrations](squash.html)
- [Code migrations](../code-migrations.html)
