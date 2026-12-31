---
layout: default
title: Getting Started
description: "Add Hyperbee.Migrations to a .NET project: install a provider, write a migration, register the services, and run it at startup."
section: Start here
nav_order: 2
---

# Getting Started

This guide walks you through adding Hyperbee.Migrations to a .NET project and running your first migration. For a complete program that you can copy, go to the page for [your provider](providers.html).

## Installation

Install the NuGet package for your database provider:

```bash
dotnet add package Hyperbee.Migrations.Providers.Aerospike
dotnet add package Hyperbee.Migrations.Providers.Couchbase
dotnet add package Hyperbee.Migrations.Providers.Cassandra
dotnet add package Hyperbee.Migrations.Providers.DynamoDB
dotnet add package Hyperbee.Migrations.Providers.MongoDB
dotnet add package Hyperbee.Migrations.Providers.MySql
dotnet add package Hyperbee.Migrations.Providers.OpenSearch
dotnet add package Hyperbee.Migrations.Providers.Postgres
dotnet add package Hyperbee.Migrations.Providers.SqlServer
dotnet add package Hyperbee.Migrations.Providers.Sqlite
```

You only need the package for the provider you are using. The Postgres package also works with [CockroachDB and YugabyteDB](postgresql.html#cockroachdb-and-yugabytedb). For AWS Managed OpenSearch (SigV4 request signing), also reference the optional `Hyperbee.Migrations.Providers.OpenSearch.Aws` extension package.

## Create Your First Migration

A migration is a class that inherits from `Migration` and is decorated with a `[Migration]` attribute. The numeric argument determines execution order.

```csharp
using Hyperbee.Migrations;

[Migration(1)]
public class CreateUsersTable : Migration
{
    public override async Task UpAsync(CancellationToken cancellationToken = default)
    {
        // Your database operations here
    }
}
```

Migrations run in order and are tracked so they execute only once.

## Register Services

Register the migration framework in your DI container. Each provider has its own extension method. The container must also have
`IConfiguration` and logging, which `WebApplication.CreateBuilder` and `Host.CreateApplicationBuilder` add for you.

If you add no assembly, the runner uses the assembly that calls the extension method.

### PostgreSQL

```csharp
services.AddNpgsqlDataSource(connectionString);
services.AddPostgresMigrations(options =>
{
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### MySQL and MariaDB

```csharp
services.AddSingleton(_ => new MySqlDataSource(connectionString));
services.AddMySqlMigrations(options =>
{
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### SQL Server

```csharp
services.AddSqlServerConnection(connectionString);
services.AddSqlServerMigrations(options =>
{
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### SQLite

```csharp
services.AddSqliteConnection("Data Source=app.db");
services.AddSqliteMigrations(options =>
{
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### Cassandra

```csharp
services.AddSingleton<ICluster>(_ => Cluster.Builder().AddContactPoint("127.0.0.1").Build());
services.AddSingleton(provider => provider.GetRequiredService<ICluster>().Connect());
services.AddCassandraMigrations(options =>
{
    options.Keyspace = "myapp_migrations";
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### DynamoDB

```csharp
services.AddSingleton<IAmazonDynamoDB>(_ => new AmazonDynamoDBClient());
services.AddDynamoDBMigrations(options =>
{
    options.TableName = "myapp_migrations";
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### MongoDB

```csharp
services.AddSingleton<IMongoClient>(_ => new MongoClient(connectionString));
services.AddMongoDBMigrations(options =>
{
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### Aerospike

```csharp
services.AddSingleton<IAsyncClient>(new AsyncClient(host, port));
services.AddSingleton<IAerospikeClient>(provider =>
    (IAerospikeClient)provider.GetRequiredService<IAsyncClient>());
services.AddAerospikeMigrations(options =>
{
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### Couchbase

```csharp
services.AddCouchbase(options => { /* cluster config */ });
services.AddCouchbaseMigrations(options =>
{
    options.BucketName = "myapp";
    options.LockName = "migration-lock"; // required while locking is on
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

### OpenSearch

```csharp
services.AddOpenSearchClient(new Uri("http://localhost:9200"), auth =>
{
    auth.Mode = OpenSearchAuthenticationMode.Basic;
    auth.UserName = "admin";
    auth.Password = "password";
});
services.AddOpenSearchMigrations(options =>
{
    options.Assemblies.Add(typeof(CreateUsersTable).Assembly);
});
```

## Run Migrations

### In-Process (Application Startup)

Resolve the `MigrationRunner` from the service provider and call `RunAsync`. This is the simplest approach -- migrations execute when your application starts.

```csharp
var runner = app.Services.GetRequiredService<MigrationRunner>();
await runner.RunAsync();
```

### Standalone Runner

For production environments you may prefer to run migrations outside your application process. See the sample runners in the `runners/` directory for ready-made examples. You can also use `FromPaths` in configuration to load migration assemblies at runtime, which is useful for deploying migrations independently from the application.

## Next Steps

- [Concepts](concepts.html) -- Understand how the migration framework works
- [Code Migrations](code-migrations.html) -- Write code-based migrations with full provider access
- [Resource Migrations](resource-migrations.html) -- Use declarative, file-based migrations
- [Providers](providers.html) -- A complete example, options, and squash steps for [Aerospike](aerospike.html), [Cassandra](cassandra.html), [Couchbase](couchbase.html), [DynamoDB](dynamodb.html), [MongoDB](mongodb.html), [MySQL](mysql.html), [OpenSearch](opensearch.html), [PostgreSQL](postgresql.html), [SQL Server](sqlserver.html), and [SQLite](sqlite.html)
