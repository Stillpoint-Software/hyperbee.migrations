---
layout: default
title: Aerospike Provider
nav_label: Aerospike
description: "Run versioned Aerospike migrations from .NET: install the package, register the client, create indexes, seed records, and write C# migrations."
section: Providers
nav_order: 1
---

# Aerospike Provider

The Aerospike provider creates secondary indexes from short scripts, writes records from JSON files, and runs C# code that uses the Aerospike client.

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.Aerospike
```

It works with Aerospike 6 and later. The package brings `Aerospike.Client` with it.

**The namespace must allow records that expire**, because the lock uses one. In Docker, start the server with `-e DEFAULT_TTL=86400`. See [Requirements](aerospike/reference.html#requirements).

## Register

Register the client under both of its interfaces, then the migrations:

```csharp
// Program.cs
using Aerospike.Client;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Aerospike;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

using Host = Microsoft.Extensions.Hosting.Host; // Aerospike.Client also has a Host

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

var client = new AsyncClient( "localhost", 3000 );

builder.Services.AddSingleton<IAsyncClient>( client );
builder.Services.AddSingleton<IAerospikeClient>( client );

builder.Services.AddAerospikeMigrations( options =>
{
    options.Namespace = "test"; // for the ledger and the lock
} );

using var host = builder.Build();

await host.Services.GetRequiredService<AerospikeMigrationRunner>().RunAsync();
```

- A console application also needs the package `Microsoft.Extensions.Hosting`. A web application already has it.
- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `AerospikeMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).


## Write a resource migration

A resource migration runs files that are embedded in your assembly. Put them in a folder named `Resources/{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    statements.pql
    test/users/
      admin.json
```

`Resources/1000-CreateUsers/statements.pql`:

```sql
-- WAIT: continue only when the index is ready.
CREATE INDEX WAIT idx_users_email ON test.users (email) STRING;
```

`Resources/1000-CreateUsers/test/users/admin.json`:

```json
{
  "id": "admin",
  "name": "Admin",
  "email": "admin@example.com"
}
```

The folder names the namespace and the set. The `id` field becomes the record key, and the other fields become bins.

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Aerospike.Resources;

[Migration( 1000 )]
public class CreateUsers( AerospikeResourceRunner<CreateUsers> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.StatementsFromAsync( "statements.pql", cancellationToken );
        await runner.DocumentsFromAsync( ["test/users"], cancellationToken );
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

Inject `IAsyncClient`, `IAerospikeClient`, or any other registered service, for everything that the scripts don't cover:

```csharp
using Aerospike.Client;
using Hyperbee.Migrations;

[Migration( 2000 )]
public class SeedRoles( IAsyncClient client ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await client.Put( null, cancellationToken,
            new Key( "test", "roles", "admin" ),
            new Bin( "name", "Administrator" ),
            new Bin( "level", 10 ) );
    }
}
```

`Put` replaces the bins of an existing record, so this is safe to repeat. Aerospike can't undo a migration that stops partway.

## Run it

Start the application. The first run creates the index, writes both records, and records both versions. The next run finds the records and does nothing.

To see what has run, query the ledger set in `aql`:

```sql
SELECT * FROM test.SchemaMigrations
```

To run migrations as a separate deployment step, use the [standalone runner](aerospike/reference.html#standalone-runner).

## Next steps

- [Aerospike resource migrations](aerospike/resource-migrations.html): folders, scripts, seed documents, and undo scripts.
- [Aerospike statements](aerospike/statements.html): every statement that a script can contain.
- [Squash Aerospike migrations](aerospike/squash.html): replace a long history with one migration.
- [Aerospike reference](aerospike/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
