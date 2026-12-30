---
layout: default
title: MongoDB Provider
nav_label: MongoDB
description: "Run versioned MongoDB migrations from .NET: install the package, register the client, create indexes, seed documents, and write C# migrations."
section: Providers
nav_order: 3
---

# MongoDB Provider

The MongoDB provider creates collections and indexes from short scripts, inserts documents from JSON files, and runs C# code that uses the MongoDB driver.

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.MongoDB
```

It works with MongoDB 6.0 and later, as a replica set or a single server. The package brings `MongoDB.Driver` with it.

## Register

Register an `IMongoClient`, then the migrations:

```csharp
// Program.cs
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MongoDB;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using MongoDB.Driver;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddSingleton<IMongoClient>( new MongoClient( "mongodb://localhost:27017" ) );

builder.Services.AddMongoDBMigrations();

using var host = builder.Build();

await host.Services.GetRequiredService<MongoDBMigrationRunner>().RunAsync();
```

- A console application also needs the package `Microsoft.Extensions.Hosting`. A web application already has it.
- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `MongoDBMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).


## Write a resource migration

A resource migration runs files that are embedded in your assembly. Put them in a folder named `Resources/{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    statements.pql
    app/users/
      admin.json
```

`Resources/1000-CreateUsers/statements.pql`:

```sql
-- One account per email address.
CREATE UNIQUE INDEX idx_users_email ON app.users (email);
```

`Resources/1000-CreateUsers/app/users/admin.json`:

```json
{
  "_id": "admin",
  "name": "Admin",
  "email": "admin@example.com"
}
```

The folder names the database and the collection.

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MongoDB.Resources;

[Migration( 1000 )]
public class CreateUsers( MongoDBResourceRunner<CreateUsers> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.StatementsFromAsync( "statements.pql", cancellationToken );
        await runner.DocumentsFromAsync( ["app/users"], cancellationToken );
    }
}
```

Embed the files in the project file:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\**\*.pql" />
  <EmbeddedResource Include="Resources\**\*.json" />
</ItemGroup>
```

The `ResourceLocation` attribute in the registration example names the folder: the project's root namespace, plus `Resources`.

## Write a code migration

Inject `IMongoClient`, or any other registered service, for everything that the scripts don't cover, such as updates, validators, and time series:

```csharp
using Hyperbee.Migrations;
using MongoDB.Bson;
using MongoDB.Driver;

[Migration( 2000 )]
public class AddUserStatus( IMongoClient client ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var users = client.GetDatabase( "app" ).GetCollection<BsonDocument>( "users" );

        await users.UpdateManyAsync(
            Builders<BsonDocument>.Filter.Exists( "status", false ),
            Builders<BsonDocument>.Update.Set( "status", "active" ),
            cancellationToken: cancellationToken );
    }
}
```

Make the work safe to repeat, as the filter does here. MongoDB can't undo a migration that stops partway.

## Run it

Start the application. The first run creates the index, inserts the document, and records both versions. The next run finds the records and does nothing.

To see what has run, open the `migration` database in `mongosh`:

```javascript
db.ledger.find()
```

To run migrations as a separate deployment step, use the [standalone runner](mongodb/reference.html#standalone-runner).

## Next steps

- [MongoDB resource migrations](mongodb/resource-migrations.html): folders, scripts, seed documents, and undo scripts.
- [MongoDB statements](mongodb/statements.html): every statement that a script can contain.
- [Squash MongoDB migrations](mongodb/squash.html): replace a long history with one migration.
- [MongoDB reference](mongodb/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
