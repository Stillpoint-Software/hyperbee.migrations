# Hyperbee.Migrations.Providers.Cassandra

The Apache Cassandra and ScyllaDB provider for [Hyperbee.Migrations](https://github.com/Stillpoint-Software/hyperbee.migrations) -- a versioned, journaled migration framework for .NET. Built on `CassandraCSharpDriver`.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.Cassandra
```

## Quick start

```csharp
using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra;

var builder = WebApplication.CreateBuilder( args );

builder.Services.AddSingleton<ICluster>( _ => Cluster.Builder().AddContactPoint( "127.0.0.1" ).Build() );
builder.Services.AddSingleton( provider => provider.GetRequiredService<ICluster>().Connect() );
builder.Services.AddCassandraMigrations();

var app = builder.Build();

await app.Services
    .GetRequiredService<CassandraMigrationRunner>()
    .RunAsync( app.Lifetime.ApplicationStopping );

app.Run();
```

A migration runs `.cql` scripts through `CassandraResourceRunner`:

```csharp
[Migration( 1000 )]
public class CreateUsers( CassandraResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.AllCqlFromAsync( cancellationToken );
}
```

Put the scripts in `Resources/1000-CreateUsers/`, mark them `<EmbeddedResource>`, and name the folder once per assembly:

```csharp
[assembly: ResourceLocation( "Acme.App.Migrations.Resources" )]
```

## Before you write migrations

- **A failed migration is not rolled back.** The next run stops with `MigrationInterruptedException` until you have checked the tables, so keep each migration small.
- **Write the keyspace in front of every name**, as in `shop.users`. A script cannot contain `USE`.
- **Give each application its own `Keyspace` option** when several share a cluster. It holds the ledger and the lock.

## Documentation

For configuration reference, resource layout and operational guidance, see:

**https://stillpoint-software.github.io/hyperbee.migrations/cassandra.html**
