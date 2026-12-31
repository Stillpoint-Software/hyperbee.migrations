---
layout: default
title: DynamoDB resource migrations
nav_label: Resource migrations
description: "Run embedded DynamoDB scripts as migrations: folders, project file, script format, seed documents, and undo scripts."
parent: DynamoDB Provider
nav_order: 1
---

# DynamoDB resource migrations

A resource migration runs scripts, and writes items from JSON files, that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the DynamoDB details.

## Folder and project file

Give each migration a folder named `{version}-{ClassName}`:

```
MyApp/
  Migrations/
    CreateUsers.cs
    AddUserEmailIndex.cs
  Resources/
    1000-CreateUsers/
      statements.pql
      users/                <- table
        admin.json
    2000-AddUserEmailIndex/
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

Name the folder once per assembly. The value is the project's root namespace, plus `Resources`:

```csharp
using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "MyApp.Resources" )]
```

Without the attribute, the provider looks in the namespace of the migration class.

## Run scripts

`StatementsFromAsync` runs the files that you name, in that order. Include the `.pql` extension:

```csharp
await runner.StatementsFromAsync( ["tables.pql", "indexes.pql"], cancellationToken );
```

It reads every file before it runs the first one, so a mistake in the last file stops the migration before anything changes.

There is no time limit unless you pass one, because building an index on a large table can take hours.

## Write the scripts

DynamoDB has a language for items, PartiQL, but none for tables. A table statement names the operation and the table, and carries the parameters of the matching AWS API call as JSON. [DynamoDB statements](statements.html) lists them all.

```sql
-- Add an index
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

-- PartiQL
UPDATE "users" SET email = 'root@example.com' WHERE id = 'admin';
```

- End each statement with `;`.
- Comments are `-- line`, `// line`, or `/* block */`.
- Keywords can be in upper or lower case.

**Change one thing per migration.** What ran before an error stays, so a failure then leaves little to repair.

## Seed documents

Put the JSON files in a folder named for the table, and pass that name:

```csharp
await runner.DocumentsFromAsync( ["users", "products"], cancellationToken );
```

```json
{
  "id": "admin",
  "name": "Admin",
  "email": "admin@example.com"
}
```

- Each file holds one item, as plain JSON. The files are written in name order.
- The file name is only a label. The item must contain the table's key.
- An item with the same key is replaced, so a second run does no harm.
- **A folder without files fails** with a `MigrationException`.

## Undo a migration

Override `DownAsync`, and run a second script with the opposite statements:

```csharp
using Hyperbee.Migrations.Providers.DynamoDB.Resources;

[Migration( 2000 )]
public class AddUserEmailIndex( DynamoDBResourceRunner<AddUserEmailIndex> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.down.pql", cancellationToken );
}
```

```sql
-- statements.down.pql
UPDATE TABLE users { "GlobalSecondaryIndexUpdates": [{ "Delete": { "IndexName": "by_email" } }] };
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. To remove seed documents, use a PartiQL `DELETE`.

## Methods

`DynamoDBResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it does |
|--------|--------------|
| `StatementsFromAsync( name, cancellationToken )` | Runs one file. |
| `StatementsFromAsync( names, cancellationToken )` | Runs several files, in order. |
| `StatementsFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for the whole call. |
| `DocumentsFromAsync( tables, cancellationToken )` | Writes the items in one or more folders. |

A script that isn't embedded in the assembly fails with `FileNotFoundException`.

## See also

- [DynamoDB statements](statements.html)
- [DynamoDB reference](reference.html)
- [Squash DynamoDB migrations](squash.html)
- [Code migrations](../code-migrations.html)
