---
layout: default
title: OpenSearch Provider
nav_label: OpenSearch
description: "Run versioned OpenSearch migrations from .NET: install the package, register the client, create indices and templates, and write C# migrations."
section: Providers
nav_order: 4
---

# OpenSearch Provider

The OpenSearch provider manages indices, mappings, aliases, templates, and ISM policies from short scripts, loads documents in bulk, and runs C# code that uses the OpenSearch client. It also supports Amazon OpenSearch Service.

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.OpenSearch
```

It works with OpenSearch 2.0 and later. The package brings `OpenSearch.Client` with it. For Amazon OpenSearch Service, also add the package that signs requests:

```shell
dotnet add package Hyperbee.Migrations.Providers.OpenSearch.Aws
```

## Register

Register the client, then the migrations:

```csharp
// Program.cs
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.OpenSearch;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddOpenSearchClient( new Uri( "https://localhost:9200" ), auth =>
{
    auth.Mode = OpenSearchAuthenticationMode.Basic;
    auth.UserName = "admin";
    auth.Password = "password";
} );

builder.Services.AddOpenSearchMigrations();

using var host = builder.Build();

await host.Services.GetRequiredService<OpenSearchMigrationRunner>().RunAsync();
```

- A console application also needs the package `Microsoft.Extensions.Hosting`. A web application already has it.
- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `OpenSearchMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).
- For API keys, client certificates, and Amazon OpenSearch Service, see [Authentication](opensearch/reference.html#authentication).
- For production, call `builder.Services.WithProductionDefaults()` first. See [Production defaults](opensearch/reference.html#production-defaults).

## Write a resource migration

A resource migration runs files that are embedded in your assembly. Put them in a folder named `Resources/{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    statements.pql
```

`Resources/1000-CreateUsers/statements.pql`:

```sql
CREATE INDEX users-v1 IF NOT EXISTS WITH BODY {
  "settings": { "number_of_shards": 1, "number_of_replicas": 1 },
  "mappings": {
    "properties": {
      "name":  { "type": "text" },
      "email": { "type": "keyword" }
    }
  }
};

ALIAS ADD users ON users-v1;
```

The application uses the alias `users`, so a later migration can move it to a new index.

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.OpenSearch.Resources;

[Migration( 1000 )]
public class CreateUsers( OpenSearchResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );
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

Inject `IOpenSearchClient`, or any other registered service, for everything that the scripts don't cover:

```csharp
using Hyperbee.Migrations;
using OpenSearch.Client;

[Migration( 2000 )]
public class SeedAdmin( IOpenSearchClient client ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var response = await client.IndexAsync(
            new { name = "Admin", email = "admin@example.com" },
            request => request.Index( "users" ).Id( "admin" ),
            cancellationToken );

        if ( !response.IsValid )
            throw new MigrationException( response.DebugInformation );
    }
}
```

The client doesn't throw when a request fails, so check `IsValid`. The fixed id makes this safe to repeat. OpenSearch can't undo a migration that stops partway.

## Run it

Start the application. The first run creates the index and the alias, adds the document, and records both versions. The next run finds the records and does nothing.

To see what has run:

```
GET /.migrations/_search
```

To run migrations as a separate deployment step, use the [standalone runner](opensearch/reference.html#standalone-runner).

## Next steps

- [OpenSearch resource migrations](opensearch/resource-migrations.html): folders, scripts, and undo scripts.
- [OpenSearch statements](opensearch/statements.html): every statement that a script can contain.
- [Squash OpenSearch migrations](opensearch/squash.html): replace a long history with one migration.
- [OpenSearch reference](opensearch/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
