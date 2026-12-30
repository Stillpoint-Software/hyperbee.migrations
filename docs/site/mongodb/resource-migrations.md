---
layout: default
title: MongoDB resource migrations
nav_label: Resource migrations
description: "Run embedded MongoDB scripts as migrations: folders, project file, script format, seed documents, and undo scripts."
parent: MongoDB Provider
nav_order: 1
---

# MongoDB resource migrations

A resource migration runs scripts, and inserts documents from JSON files, that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the MongoDB details.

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
      app/users/            <- database/collection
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

Name the folder once per assembly. The value is the project's root namespace, plus `Resources`. Without it, scripts fail with `NotSupportedException`, and seed documents are skipped without an error.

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

Scripts use a small language with SQL-like statements for collections and indexes. It isn't `mongosh` JavaScript. [MongoDB statements](statements.html) lists them all.

```sql
-- Collections are optional: MongoDB also creates one with its first document.
CREATE COLLECTION app.orders;

CREATE INDEX idx_orders_customer ON app.orders (customerId, createdDate);
CREATE UNIQUE INDEX idx_orders_number ON app.orders (number);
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
    { "statement": "CREATE INDEX idx_orders_customer ON app.orders (customerId, createdDate)" }
  ]
}
```

## Seed documents

Put the JSON files in a folder named for the database and the collection, and pass that path:

```csharp
await runner.DocumentsFromAsync( ["app/users", "app/products"], cancellationToken );
```

```json
{
  "_id": "admin",
  "name": "Admin",
  "email": "admin@example.com",
  "createdDate": { "$date": "2026-01-01T00:00:00Z" }
}
```

- Each file holds one document. The files are inserted in name order.
- The file name is only a label. If the document has no `_id`, MongoDB assigns one.
- Documents can use MongoDB Extended JSON, such as `$date` and `$oid`.
- The path needs exactly two parts, `database/collection`.
- **A path without files is not an error.** If documents are missing after a run, check that the files are embedded.

## Undo a migration

Override `DownAsync`, and run a second script with the opposite statements:

```csharp
[Migration( 2000 )]
public class AddOrderIndex( MongoDBResourceRunner<AddOrderIndex> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.down.pql", cancellationToken );
}
```

```sql
-- statements.down.pql
DROP INDEX idx_orders_customer ON app.orders;
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. Only the OpenSearch provider reads a `rollback` field in a JSON file. To remove seed documents, delete them from C#.

## Methods

`MongoDBResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it does |
|--------|--------------|
| `StatementsFromAsync( name, cancellationToken )` | Runs one file. |
| `StatementsFromAsync( names, cancellationToken )` | Runs several files, in order. |
| `StatementsFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for the whole call. |
| `DocumentsFromAsync( paths, cancellationToken )` | Inserts the documents in one or more folders. |

## See also

- [MongoDB statements](statements.html)
- [MongoDB reference](reference.html)
- [Squash MongoDB migrations](squash.html)
- [Code migrations](../code-migrations.html)
