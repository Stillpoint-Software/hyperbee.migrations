---
layout: default
title: Couchbase Provider
nav_label: Couchbase
description: "Run versioned Couchbase migrations from .NET: install the package, register the cluster, create indexes, seed documents, and write C# migrations."
section: Providers
nav_order: 2
---

# Couchbase Provider

The Couchbase provider creates buckets, scopes, collections, and indexes from SQL++ (N1QL) scripts, writes documents from JSON files, and runs C# code that uses the Couchbase SDK.

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.Couchbase
```

It works with Couchbase Server 7.0 and later. The package brings the Couchbase SDK with it.

## Register

Register the cluster, then the migrations. `BucketName` and `LockName` have no default, so set both:

```csharp
// Program.cs
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Couchbase;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddCouchbase( options =>
{
    options.WithConnectionString( "couchbase://localhost" );
    options.WithPasswordAuthentication( "Administrator", "password" );
} );

builder.Services.AddCouchbaseMigrations( options =>
{
    options.BucketName = "app";
    options.LockName = "migration-lock";
} );

using var host = builder.Build();

await host.Services.GetRequiredService<CouchbaseMigrationRunner>().RunAsync();
```

- A console application also needs the package `Microsoft.Extensions.Hosting`. A web application already has it.
- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `CouchbaseMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).
- The first run creates the bucket if it doesn't exist, with a scope and a collection for the ledger. See [Ledger](couchbase/reference.html#ledger).

## Write a resource migration

A resource migration runs files that are embedded in your assembly. Put them in a folder named `Resources/{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    statements.pql
    app/_default/
      admin.json
```

`Resources/1000-CreateUsers/statements.pql`:

```sql
CREATE INDEX idx_users_email ON `app` (email) WHERE type = 'user';
```

`Resources/1000-CreateUsers/app/_default/admin.json`:

```json
{
  "id": "user::admin",
  "type": "user",
  "name": "Admin",
  "email": "admin@example.com"
}
```

The folder names the bucket and the collection. The `id` field becomes the document key.

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Couchbase.Resources;

[Migration( 1000 )]
public class CreateUsers( CouchbaseResourceRunner<CreateUsers> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.StatementsFromAsync( "statements.pql", cancellationToken );
        await runner.DocumentsFromAsync( ["app/_default"], cancellationToken );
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

Inject `IClusterProvider`, or any other registered service, for everything that the scripts don't cover:

```csharp
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations;

[Migration( 2000 )]
public class SeedRoles( IClusterProvider clusterProvider ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var cluster = await clusterProvider.GetClusterAsync();
        var bucket = await cluster.BucketAsync( "app" );
        var collection = bucket.DefaultCollection();

        await collection.UpsertAsync( "role::admin", new { type = "role", name = "Administrator" } );
    }
}
```

`UpsertAsync` replaces an existing document, so this is safe to repeat. Couchbase can't undo a migration that stops partway.

## Run it

Start the application. The first run creates the index, writes both documents, and records both versions. The next run finds the records and does nothing.

To see what has run:

```sql
SELECT META(l).id, l.* FROM `app`.`migrations`.`ledger` AS l;
```

To run migrations as a separate deployment step, use the [standalone runner](couchbase/reference.html#standalone-runner).

## Next steps

- [Couchbase resource migrations](couchbase/resource-migrations.html): folders, scripts, seed documents, and undo scripts.
- [Couchbase statements](couchbase/statements.html): every statement that a script can contain.
- [Squash Couchbase migrations](couchbase/squash.html): replace a long history with one migration.
- [Couchbase reference](couchbase/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
