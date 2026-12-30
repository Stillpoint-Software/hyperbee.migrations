---
layout: default
title: Aerospike resource migrations
nav_label: Resource migrations
description: "Run embedded Aerospike scripts as migrations: folders, project file, script format, seed documents, and undo scripts."
parent: Aerospike Provider
nav_order: 1
---

# Aerospike resource migrations

A resource migration runs scripts, and writes records from JSON files, that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the Aerospike details.

## Folder and project file

Give each migration a folder named `{version}-{ClassName}`:

```
MyApp/
  Migrations/
    CreateUsers.cs
    AddOrderIndex.cs
  Resources/
    1000-CreateUsers/
      statements.pql
      test/users/           <- namespace/set
        admin.json
    2000-AddOrderIndex/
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
await runner.StatementsFromAsync( ["users.pql", "orders.pql"], cancellationToken );
```

## Write the scripts

Scripts use statements like those in AQL. [Aerospike statements](statements.html) lists them all.

```sql
-- WAIT: continue only when the index is ready.
CREATE INDEX WAIT idx_orders_customer ON test.orders (customerId) STRING;
CREATE INDEX WAIT idx_orders_total ON test.orders (total) NUMERIC;
```

- End each statement with `;`.
- Comments are `-- line`, `// line`, or `/* block */`.
- Keywords can be in upper or lower case.
- Put a name in backticks if it has other characters than letters, digits, `_`, and `-`.

### JSON form

Older projects use a file named `statements.json`, or one that ends in `.statements.json`. It still works, but use `.pql` for new migrations:

```json
{
  "statements": [
    { "statement": "CREATE INDEX WAIT idx_orders_total ON test.orders (total) NUMERIC" }
  ]
}
```

## Seed documents

Put the JSON files in a folder named for the namespace and the set, and pass that path:

```csharp
await runner.DocumentsFromAsync( ["test/users", "test/products"], cancellationToken );
```

```json
{
  "id": "admin",
  "name": "Admin",
  "email": "admin@example.com",
  "active": 1
}
```

- Each document needs an `id` or a `PK` field with a text value. It becomes the record key.
- The other fields become bins. Nested objects and arrays are stored as JSON text.
- A file can hold one document, or an array of documents.
- An existing record keeps its other bins, and gets the values from the file.
- **A path without files is not an error.** If records are missing after a run, check that the files are embedded.

## Undo a migration

Override `DownAsync`, and run a second script with the opposite statements:

```csharp
[Migration( 2000 )]
public class AddOrderIndex( AerospikeResourceRunner<AddOrderIndex> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.down.pql", cancellationToken );
}
```

```sql
-- statements.down.pql
DROP INDEX test idx_orders_customer;
DROP INDEX test idx_orders_total;
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. Only the OpenSearch provider reads a `rollback` field in a JSON file. To remove records, delete them from C#.

## Methods

`AerospikeResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it does |
|--------|--------------|
| `StatementsFromAsync( name, cancellationToken )` | Runs one file. |
| `StatementsFromAsync( names, cancellationToken )` | Runs several files, in order. |
| `StatementsFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for the whole call. |
| `DocumentsFromAsync( path, cancellationToken )` | Writes the documents in one folder. |
| `DocumentsFromAsync( paths, cancellationToken )` | Writes the documents in several folders. |
| `DocumentsFromAsync( paths, timeout, cancellationToken )` | The same, with a time limit for the whole call. |
| `CreateIndexAsync( ns, set, index, bin, type, ... )` | Creates an index from C#, and waits until it is ready. |
| `IndexExistsAsync( ns, index )` | Checks for an index. |
| `DropIndexAsync( ns, set, index )` | Deletes an index. |
| `UpsertDocumentAsync( ns, set, id, bins, cancellationToken )` | Writes one record. |

## See also

- [Aerospike statements](statements.html)
- [Aerospike reference](reference.html)
- [Squash Aerospike migrations](squash.html)
- [Code migrations](../code-migrations.html)
