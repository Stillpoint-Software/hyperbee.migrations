---
layout: default
title: Cassandra Provider
nav_label: Cassandra
description: "Run versioned Apache Cassandra and ScyllaDB migrations from .NET: install the package, register a session, and write your first CQL and C# migrations."
section: Providers
nav_order: 1
---

# Cassandra Provider

The Cassandra provider runs plain `.cql` files, or C# code that uses the Cassandra driver, on Apache Cassandra and ScyllaDB. **A failed migration is not rolled back**, because Cassandra can't undo a schema change. The runner stops the next run instead. See [When a migration fails](cassandra/reference.html#when-a-migration-fails).

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.Cassandra
```

It works with Cassandra 4.0 and later, and with ScyllaDB. The package brings `CassandraCSharpDriver` with it.

## Register

Register an `ISession`, then the migrations:

```csharp
// Program.cs
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Cassandra;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

// The driver has a class named Host too, so this file doesn't import its namespace.
builder.Services.AddSingleton<Cassandra.ICluster>( _ => CassandraClusterFactory.Create( "Contact Points=localhost" ) );
builder.Services.AddSingleton( services => services.GetRequiredService<Cassandra.ICluster>().Connect() );

builder.Services.AddCassandraMigrations( options => options.Keyspace = "myapp_migrations" );

using var host = builder.Build();

await host.Services.GetRequiredService<CassandraMigrationRunner>().RunAsync();
```

- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `CassandraMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).
- **Give each application its own `Keyspace`** when several share a cluster. With the same one, they would share a lock and read each other's records.
- You can also build the cluster with the driver's `Cluster.Builder()`.
- **For the very first run, start one runner.** Two nodes that create the same table at the same moment can end up with different versions of it.

## Write a resource migration

A resource migration runs files that are embedded in your assembly. Put them in a folder named `Resources/{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    CreateUsers.cql
```

`Resources/1000-CreateUsers/CreateUsers.cql`:

```sql
-- One replica is enough for a test server. In production, use three.
CREATE KEYSPACE IF NOT EXISTS shop
    WITH replication = {'class': 'NetworkTopologyStrategy', 'replication_factor': 1};

CREATE TABLE IF NOT EXISTS shop.users
(
    id    int PRIMARY KEY,
    name  text,
    email text
);
```

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Cassandra.Resources;

[Migration( 1000 )]
[StructuralOnly]
public class CreateUsers( CassandraResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllCqlFromAsync( cancellationToken );
}
```

Embed the files in the project file:

```xml
<ItemGroup>
  <EmbeddedResource Include="Resources\**\*.cql" />
</ItemGroup>
```

The `ResourceLocation` attribute in the registration example names the folder: the project's root namespace, plus `Resources`.

## Write a code migration

Inject `ISession`, or any other registered service, when the work needs parameters or logic:

```csharp
using Cassandra;
using Hyperbee.Migrations;

[Migration( 2000 )]
[DataMigration]
public class SeedAdmin( ISession session ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => session.ExecuteAsync( new SimpleStatement(
            "INSERT INTO shop.users (id, name, email) VALUES (?, ?, ?)", 1, "Admin", "admin@example.com" ) );
}
```

Make the work safe to repeat. An `INSERT` is, because it replaces the row with the same key.

### Change a large table in batches

A migration may change a large table in small batches for as long as it needs. This one fills a new column, one page at a time. It expects every row to have a `first_name` and a `last_name`:

```csharp
using Cassandra;
using Hyperbee.Migrations;

[Migration( 3000 )]
[DataMigration]
public class BackfillFullName( ISession session ) : Migration, IContinuousMigration
{
    private byte[] _position;
    private bool _done;

    public Task<bool> StartAsync( CancellationToken cancellationToken = default ) => Task.FromResult( true );

    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var page = await session.ExecuteAsync( new SimpleStatement(
                "SELECT id, first_name, last_name, full_name, WRITETIME(first_name) AS t1, WRITETIME(last_name) AS t2 FROM shop.users" )
            .SetAutoPage( false ).SetPageSize( 100 ).SetPagingState( _position ) );

        foreach ( var row in page.Where( row => row.GetValue<string>( "full_name" ) == null ) )
        {
            // As old as the values it is made of, so whatever the application writes wins.
            await session.ExecuteAsync( new SimpleStatement(
                "UPDATE shop.users USING TIMESTAMP ? SET full_name = ? WHERE id = ?",
                Math.Max( row.GetValue<long>( "t1" ), row.GetValue<long>( "t2" ) ),
                $"{row.GetValue<string>( "first_name" )} {row.GetValue<string>( "last_name" )}",
                row.GetValue<int>( "id" ) ) );
        }

        _position = page.PagingState;
        _done = _position == null;
    }

    public Task<bool> StopAsync( CancellationToken cancellationToken = default ) => Task.FromResult( _done );
}
```

- **First release an application that writes both the old columns and the new one.** A row that an older version changes during the copy would keep an old `full_name`.
- **No other runner starts in that time.** The lock is renewed until the migrations finish.
- **To continue a migration that was stopped, set `ForceResume = true` for one run.** Finished rows stay, so write the migration to skip them.
- **A canceled run doesn't throw.** `RunAsync` logs an error and returns, so check the ledger if your deployment depends on the result.

## Run it

Start the application. The first run creates the keyspace and the table, adds the row, and records both versions. The next run finds the records and does nothing.

To see what has run:

```sql
SELECT record_id, run_on FROM myapp_migrations.ledger;
```

To run migrations as a separate deployment step, use the [standalone runner](cassandra/reference.html#standalone-runner).

## Next steps

- [Cassandra resource migrations](cassandra/resource-migrations.html): folders, scripts, and undo scripts.
- [Squash Cassandra migrations](cassandra/squash.html): replace a long history with one migration.
- [Cassandra reference](cassandra/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
