---
layout: default
title: MongoDB Provider
description: "Set up the MongoDB provider: client registration, options, statements for collections and indexes, seed documents, locking, and rollback."
nav_order: 11
---

# MongoDB Provider

The `Hyperbee.Migrations.Providers.MongoDB` package provides MongoDB support for Hyperbee Migrations. It manages collections, indexes, and document seeding through both code and resource-based migrations using a small SQL-flavored statement grammar. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.MongoDB
```

Resource files (statement JSON, seed documents) ship as embedded resources from the migration project's csproj. The provider targets MongoDB Server 6+ (replica set or standalone).

## Configuration

Register `IMongoClient` and the migration services with the DI container. `MongoClient` is thread-safe and intended to be a singleton.

```csharp
services.AddSingleton<IMongoClient>( new MongoClient( connectionString ) );

services.AddMongoDBMigrations( options =>
{
    options.DatabaseName    = "migration";   // default
    options.CollectionName  = "ledger";      // default
    options.LockingEnabled  = true;          // default
} );
```

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| DatabaseName | string | "migration" | Database holding the ledger and lock documents. |
| CollectionName | string | "ledger" | Collection holding the ledger and (under a different `_id`) the lock document. |
| LockingEnabled | bool | true | Take the distributed lock before running. Turn it off only for tests that own their database. |
| LockName | string | "ledger" | Logical lock name surfaced in `MigrationLockUnavailableException` messages. |
| LockMaxLifetime | TimeSpan | 1 hour | How long the lock of a dead runner blocks the next one. A running migration renews it. |

For multi-provider hosts (e.g. PostgreSQL + MongoDB in the same app), resolve the typed runner `MongoDBMigrationRunner` rather than the base `MigrationRunner`. See [Multi-Provider Hosts](multi-provider-hosts.html) for the registration and invocation pattern.

## Resource layout

A migration's resources live in a folder named after the migration class (or version). Statements live in `statements.json`; seed documents (optional) live in `<database>/<collection>/<key>.json` subfolders.

```
Resources/
  1000-CreateInitialSchema/
    sample/
      users/
        user1.json
        user2.json
      products/
        product1.json
        product2.json
  2000-AddSecondaryIndexes/
    statements.json
```

Mark each file `EmbeddedResource` in the project file:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\1000-CreateInitialSchema\sample\users\user1.json" />
  <EmbeddedResource Include="Resources\1000-CreateInitialSchema\sample\products\product1.json" />
  <EmbeddedResource Include="Resources\2000-AddSecondaryIndexes\statements.json" />
</ItemGroup>
```

## Statement grammar

Statements use a small SQL-flavored DSL -- not the Mongo-shell JavaScript syntax. Statement keywords are case-insensitive. Identifiers may be plain (`users`, `idx_users_email`) or backtick-quoted (`` `users` ``). The grammar covers the collection and index lifecycle operations that make sense as migrations.

### Statement file format

The runner accepts two file shapes. The script form (`.pql`) is the recommended default for new migrations (see [Resource migrations](resource-migrations.html)); the JSON-array form (`.statements.json`) is the original wrapper and is supported indefinitely. Both parse to the same statement list.

Script form (`Resources/2000-AddSecondaryIndexes/statements`):

```
-- Unique constraint on user email.
CREATE UNIQUE INDEX idx_users_email ON sample.users (email);

-- Common filters used by the application.
CREATE INDEX idx_users_active ON sample.users (active);
CREATE INDEX idx_users_role   ON sample.users (role);
```

JSON-array form (`Resources/2000-AddSecondaryIndexes/statements.json`):

```json
{
  "statements": [
    { "statement": "CREATE UNIQUE INDEX idx_users_email ON sample.users (email)" },
    { "statement": "CREATE INDEX idx_users_active ON sample.users (active)" },
    { "statement": "CREATE INDEX idx_users_role ON sample.users (role)" }
  ]
}
```

The script form supports `--`/`//` line comments and `/* ... */` block comments; statements are terminated by `;`. See [Resource Migrations](resource-migrations.html) for the cross-provider details.

### Statement summary

| Family | Form |
|--------|------|
| Collection lifecycle | `CREATE COLLECTION <db>.<col>` |
|                      | `DROP COLLECTION <db>.<col>` |
| Index lifecycle | `CREATE INDEX <name> ON <db>.<col>(<field1>, <field2>, ...)` |
|                 | `CREATE UNIQUE INDEX <name> ON <db>.<col>(<field1>, <field2>, ...)` |
|                 | `DROP INDEX <name> ON <db>.<col>` |
| Any command | `RUN COMMAND ON <db> { <command as Extended JSON> }` |
| Records | `INSERT INTO <db>.<col>` (intent-only -- use `DocumentsFromAsync` for actual seeding) |

The grammar is intentionally narrow. For everything else, such as validators, views, time-series collections, and index options, `RUN COMMAND` sends a [database command](https://www.mongodb.com/docs/manual/reference/command/) as you write it:

```
RUN COMMAND ON sample { "create": "log", "capped": true, "size": 1048576 };
```

A `create` command for a collection that already exists is skipped with a warning. Its options are not compared. For logic around the commands, inject `IMongoClient` and run a code migration -- see below.

```json
{
  "statements": [
    { "statement": "CREATE UNIQUE INDEX idx_users_email ON sample.users (email)" },
    { "statement": "CREATE INDEX idx_users_active ON sample.users (active)" },
    { "statement": "CREATE INDEX idx_products_category ON sample.products (category)" }
  ]
}
```

## Seed documents

Seed documents are JSON files stored at `<database>/<collection>/<key>.json`. The filename (without extension) becomes a logical key; the file body becomes the document content as a `BsonDocument`. If the document body contains an `_id` field it is used as the Mongo `_id`; otherwise Mongo assigns one.

```
Resources/1000-CreateInitialSchema/
  sample/users/
    user1.json
    user2.json
```

Example document (`sample/users/user1.json`):

```json
{
  "userId":      1,
  "name":        "Admin User",
  "email":       "admin@example.com",
  "active":      true,
  "role":        "admin",
  "createdDate": "2024-01-01T00:00:00Z"
}
```

The resource runner discovers documents by walking the `<database>/<collection>` path passed to `DocumentsFromAsync`; each `.json` file becomes one inserted document under the matching collection.

## Code migration example

Inject `IMongoClient` to interact with MongoDB directly when the operation is outside the supported grammar:

```csharp
[Migration( 3000 )]
public class SeedData( IMongoClient mongoClient, ILogger<SeedData> logger ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        logger.LogInformation( "Seeding data via code migration" );

        var db    = mongoClient.GetDatabase( "sample" );
        var users = db.GetCollection<BsonDocument>( "users" );

        await users.InsertOneAsync( new BsonDocument
        {
            { "userId",      3 },
            { "name",        "Bob Johnson" },
            { "email",       "bob@example.com" },
            { "active",      true },
            { "role",        "user" },
            { "createdDate", "2024-06-01T09:00:00Z" }
        }, cancellationToken: cancellationToken );
    }
}
```

## Resource migration example

Use `MongoDBResourceRunner<T>` to execute embedded resource files. `StatementsFromAsync` runs the SQL-flavored statements; `DocumentsFromAsync` writes seed documents.

```csharp
[Migration( 1000 )]
public class CreateInitialSchema( MongoDBResourceRunner<CreateInitialSchema> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.DocumentsFromAsync( [
            "sample/users",
            "sample/products"
        ], cancellationToken );
    }
}

[Migration( 2000 )]
public class AddSecondaryIndexes( MongoDBResourceRunner<AddSecondaryIndexes> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.json", cancellationToken );
}
```

## Locking semantics

The provider uses a single MongoDB document inside the ledger collection as a distributed lock (provider-native locking). Acquisition is one conditional upsert against a fixed `_id`: the filter matches the document only once its `ReleaseOn` has passed, so an expired lock is taken over in place, and a live lock falls through to the upsert's insert where `_id` uniqueness rejects it as `MigrationLockUnavailableException`. The runner renews `ReleaseOn` until its migrations finish, however long they take. If the runner dies, the lock expires after `LockMaxLifetime`.

Release is scoped to the acquisition that holds the document. Each acquisition stamps `LockedOn`, and the delete filters on both `_id` and that timestamp, so a runner that could not renew its lock and lost it to a successor removes nothing when it finishes. Before this, release deleted whichever document it found, which let a stale runner free its successor's lock and admit a third runner alongside it.

The lock and the ledger share the same collection (`<database>.<collection>`); reads use `ReadConcern.Majority` and `ReadPreference.Primary` so replica-set deployments see committed writes and standalones fall back to local semantics automatically.

## Rollback

Each statement entry in `statements.json` may carry an optional `rollback` field. UpAsync runs `statement` fields in declaration order; DownAsync runs `rollback` fields in reverse declaration order.

```json
{
  "statements": [
    {
      "statement": "CREATE UNIQUE INDEX idx_users_email ON sample.users (email)",
      "rollback":  "DROP INDEX idx_users_email ON sample.users"
    }
  ]
}
```

For code migrations, override `DownAsync` and reverse the operations explicitly. MongoDB has no transactional DDL boundary on standalone deployments and only limited multi-document transactions on replica sets -- prefer idempotent operations (`CREATE COLLECTION` is a no-op on existing collections; `CREATE INDEX` keys are content-addressed) and rely on the ledger to skip already-succeeded runs. Inserts written via `DocumentsFromAsync` are not automatically reversed -- pair seed inserts with explicit `DELETE` rollback statements when reversibility matters.

## Squash support

`hyperbee-migrations squash --provider mongodb` turns a range of migrations into one `.pql` file. The file holds:

- **Only what the range adds.** A new server runs the migrations before the range first, then the squash. When the range starts at your first migration, the file holds every collection, view, and index.
- **One `RUN COMMAND` statement per collection, view, and index,** with all of its options, in every database that the migrations use.
- **Not the migration ledger.** The runner creates that.

Before anything is written, the squash is applied to a new server, and the result must match the original migrations exactly. If it does not, the command fails and shows the difference.

Run the file from the squash migration:

```csharp
[Migration( 2001, Replaces = new long[] { 1000, 2000 } )]
public class Squash_2001( MongoDBResourceRunner<Squash_2001> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "Squash_2001.pql", cancellationToken );
}
```

What to watch for:

- **Documents are not carried over.** When a new database needs documents that the range inserted, insert them in a `[DataMigration]` after the squash.
- **Changing an earlier object is refused.** If the range alters or drops something that an earlier migration created, start the range at or before that migration.

The Roslyn-based `MongoDBMigrationSourceScanner` enforces the `[DataMigration]` / `[StructuralOnly]` annotation requirement for migrations using `collection.InsertOneAsync`, `BulkWriteAsync`, `UpdateManyAsync`, and related write call-sites.

See [Squashing migrations](squashing-migrations.html) for the cross-provider squash CLI + workflow.

## Production deployment

The companion runner project (`runners/Hyperbee.MigrationRunner.MongoDB`) is the recommended deployment shape. It binds the same `Migrations:*` configuration keys used by the in-process runner and is published as a Docker image alongside the other Hyperbee runners. See [Runners](runners.html) for CLI flags, the standard `appsettings.json` layout, and the `Migrations:FromAssemblies` / `Migrations:FromPaths` discovery shape.

A typical environment configuration:

```json
{
  "Mongo": {
    "ConnectionString": "mongodb://mongo.internal:27017"
  },
  "Migrations": {
    "DatabaseName":    "app",
    "CollectionName":  "ledger",
    "LockingEnabled":  true,
    "FromAssemblies":  ["Acme.App.Migrations"]
  }
}
```

## Samples

`runners/samples/Hyperbee.Migrations.MongoDB.Samples` ships sample migrations covering the supported statement surface plus seed-document and code-migration patterns:

- `1000-CreateInitialSchema` -- `DocumentsFromAsync` for seeded users and products under `sample/users` and `sample/products`
- `2000-AddSecondaryIndexes` -- `CREATE INDEX` and `CREATE UNIQUE INDEX` statements
- `3000-SeedData` -- code-migration pattern using `IMongoClient` directly
