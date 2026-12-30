---
layout: default
title: OpenSearch resource migrations
nav_label: Resource migrations
description: "Run embedded OpenSearch scripts as migrations: folders, project file, script format, and undo scripts."
parent: OpenSearch Provider
nav_order: 1
---

# OpenSearch resource migrations

A resource migration runs scripts that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the OpenSearch details.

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
      bodies/
        users.json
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
await runner.StatementsFromAsync( ["templates.pql", "indices.pql"], cancellationToken );
```

## Write the scripts

Scripts use a small language for indices, aliases, templates, and policies. [OpenSearch statements](statements.html) lists them all.

```sql
-- A body can be inline.
CREATE INDEX orders-v1 IF NOT EXISTS WITH BODY {
  "mappings": { "properties": { "total": { "type": "double" } } }
};

ALIAS ADD orders ON orders-v1;
WAIT FOR YELLOW ON orders-v1 TIMEOUT 30s;
```

- End each statement with `;`.
- Comments are `-- line`, `// line`, or `/* block */`.
- Keywords can be in upper or lower case.
- Put a name in backticks if it has other characters than letters, digits, `_`, `-`, and `.`.

### JSON form

Older projects use a file named `statements.json`, or one that ends in `.statements.json`. It still works, but use `.pql` for new migrations:

```json
{
  "statements": [
    { "statement": "ALIAS ADD orders ON orders-v1", "rollback": "ALIAS REMOVE orders ON orders-v1" }
  ]
}
```

## Add JSON bodies

Many statements take a JSON body with `WITH BODY`. There are three ways to write it.

**Inline**, for a short body:

```sql
CREATE INDEX users-v1 WITH BODY {
  "settings": { "number_of_shards": 1 }
};
```

**From a file**, for a long body. The path starts in the folder of the migration, and the file must be embedded:

```sql
CREATE INDEX users-v1 WITH BODY @bodies/users.json;
```

**By name**, to use one body more than once. Put a `BODIES` block at the start of the script:

```sql
BODIES {
  logs: {
    "mappings": { "properties": { "level": { "type": "keyword" } } }
  }
}

CREATE INDEX logs-v1 WITH BODY $logs;
CREATE INDEX logs-v2 WITH BODY $logs;
```

A file path can't start with `/`, name a drive, or contain `..`.

## Run a file in some environments

A JSON file can name the environments that it is for:

```json
{
  "context": ["production", "staging"],
  "statements": [
    { "statement": "CREATE POLICY logs-lifecycle WITH BODY @policy.json" }
  ]
}
```

The file runs if one of its contexts is in [`options.ActiveContext`](reference.html#options). Otherwise the provider skips it and writes a log message. Upper and lower case matter. A `.pql` script has no contexts, so use a [profile](../concepts.html#profiles) for the whole migration instead.

## Load documents

`BulkLoadAsync` writes many documents from C#, and tries again when the cluster is busy:

```csharp
using Hyperbee.Migrations.Providers.OpenSearch.Resources;

public record Product( string Name, double Price );

[Migration( 3000 )]
public class LoadProducts( OpenSearchResourceRunner<LoadProducts> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
    {
        Product[] products = [new( "Widget", 9.99 ), new( "Gadget", 19.99 )];

        return runner.BulkLoadAsync( "products", products, new BulkLoadOptions(), cancellationToken );
    }
}
```

| `BulkLoadOptions` | Default | Description |
|-------------------|---------|-------------|
| BatchSize | 1000 | Documents in one request. |
| MaxDegreeOfParallelism | 8 | Requests at the same time. |
| BackOffRetries | 5 | How often to try again when the cluster is busy. |
| InitialBackOff | 1 second | The first wait before trying again. |
| RefreshOnCompleted | `true` | Make the documents searchable at the end. |

## Undo a migration

Override `DownAsync`, and run a second script with `RollbackStatementsFromAsync`:

```csharp
[Migration( 2000 )]
public class AddOrders( OpenSearchResourceRunner<AddOrders> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.RollbackStatementsFromAsync( this, "statements.down.pql", cancellationToken );
}
```

```sql
-- statements.down.pql
ALIAS REMOVE orders ON orders-v1;
DROP INDEX orders-v1 IF EXISTS;
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. The statements run in the order that you write them.

In a JSON file, give every statement a `rollback` field instead, and pass the same file. Those run in reverse order. If one is missing, the provider refuses before it changes anything.

If a statement fails, see [When an undo fails](reference.html#when-an-undo-fails).

## Methods

`OpenSearchResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it does |
|--------|--------------|
| `StatementsFromAsync( name, cancellationToken )` | Runs one file. |
| `StatementsFromAsync( names, cancellationToken )` | Runs several files, in order. |
| `StatementsFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for the whole call. |
| `RollbackStatementsFromAsync( this, name, cancellationToken )` | Runs one down script. |
| `RollbackStatementsFromAsync( this, names, cancellationToken )` | Runs several, starting with the last one. |
| `BulkLoadAsync( index, documents, options, cancellationToken )` | Writes documents in batches. |

## See also

- [OpenSearch statements](statements.html)
- [OpenSearch reference](reference.html)
- [Squash OpenSearch migrations](squash.html)
- [Code migrations](../code-migrations.html)
