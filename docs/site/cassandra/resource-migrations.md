---
layout: default
title: Cassandra resource migrations
nav_label: Resource migrations
description: "Run embedded Cassandra scripts as migrations: folders, project file, script format, and undo scripts."
parent: Cassandra Provider
nav_order: 1
---

# Cassandra resource migrations

A resource migration runs `.cql` files that are embedded in your assembly. [Resource migrations](../resource-migrations.html) explains the idea for every provider. This page has the Cassandra details.

## Folder and project file

Give each migration a folder named `{version}-{ClassName}`:

```
MyApp/
  Migrations/
    CreateUsers.cs
    AddUserNotes.cs
  Resources/
    1000-CreateUsers/
      01-Tables.cql
      02-Indexes.cql
    3000-AddUserNotes/
      up.cql
      down.cql
```

Embed the files:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\**\*.cql" />
</ItemGroup>
```

Name the folder once per assembly. The value is the project's root namespace, plus `Resources`:

```csharp
using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "MyApp.Resources" )]
```

Without the attribute, the provider looks in the namespace of the migration class.

## Run every script in the folder

`AllCqlFromAsync` runs all `.cql` files in the folder, sorted by name. It also runs `.pql` files, which are the same thing here.

```csharp
using Hyperbee.Migrations.Providers.Cassandra.Resources;

[Migration( 1000 )]
public class CreateUsers( CassandraResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllCqlFromAsync( cancellationToken );
}
```

## Run scripts by name

`CqlFromAsync` runs the files that you name, in that order:

```csharp
await runner.CqlFromAsync( ["01-Tables.cql", "02-Indexes.cql"], cancellationToken );
```

A statement may take as long as the driver allows, 12 seconds by default. For a slow one, pass a longer time. `TimeSpan.Zero` means no limit:

```csharp
await runner.CqlFromAsync( "02-Indexes.cql", TimeSpan.FromMinutes( 5 ), cancellationToken );
```

## Write the scripts

Scripts are standard CQL. A file can hold several statements, separated by semicolons.

```sql
CREATE TABLE IF NOT EXISTS shop.orders
(
    user_id  int,
    order_id timeuuid,
    total    decimal,
    PRIMARY KEY (user_id, order_id)
);

CREATE INDEX IF NOT EXISTS orders_by_total ON shop.orders (total);
```

- **Write the keyspace in front of every name**, as in `shop.orders`. `USE` is refused, because it would change the keyspace of your application's session.
- **Commands of `cqlsh`**, such as `COPY` or `SOURCE`, don't work. They aren't CQL.
- **Write `IF NOT EXISTS` and `IF EXISTS`**, and add `[StructuralOnly]` to the migration class. An interrupted migration can then run again.
- **Change one thing per migration.** What ran before an error stays, so a failure then leaves little to repair.
- **After each schema change, the runner waits until all nodes that are up have it.** Two changes that overtake each other can leave nodes with different schemas.
- **An index on an existing table is filled after the statement returns.** Queries that use it can fail or miss rows until then.
- **Statements use the consistency level of your session**, which the driver sets to `LOCAL_ONE`. If a migration writes rows that must survive the loss of a node, set `QUORUM` in the `QueryOptions` of the cluster.

## Undo a migration

Override `DownAsync` and run a second script. `AllCqlFromAsync` would run both files, so name them:

```csharp
[Migration( 3000 )]
public class AddUserNotes( CassandraResourceRunner<AddUserNotes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.CqlFromAsync( "up.cql", cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default )
        => runner.CqlFromAsync( "down.cql", cancellationToken );
}
```

`DownAsync` runs when `options.Direction` is `Direction.Down`. If the script fails, the statements before the error stay.

## Seed data

Use `INSERT` statements for fixed rows. Use a [code migration](../cassandra.html#write-a-code-migration) for values that you compute, or that come from configuration. JSON seed documents are only for the document databases.

## Methods

`CassandraResourceRunner<T>` has these methods. `T` is the migration class.

| Method | What it runs |
|--------|--------------|
| `AllCqlFromAsync( cancellationToken )` | Every `.cql` and `.pql` file in the folder. |
| `AllCqlFromAsync( timeout, cancellationToken )` | The same, with a time limit for each statement. |
| `CqlFromAsync( name, cancellationToken )` | One file. |
| `CqlFromAsync( names, cancellationToken )` | Several files, in order. |
| `CqlFromAsync( names, timeout, cancellationToken )` | The same, with a time limit for each statement. |

A name that isn't embedded in the assembly fails with `FileNotFoundException`.

## See also

- [Cassandra reference](reference.html)
- [Squash Cassandra migrations](squash.html)
- [Code migrations](../code-migrations.html)
