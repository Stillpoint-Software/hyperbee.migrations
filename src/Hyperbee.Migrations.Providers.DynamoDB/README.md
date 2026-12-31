# Hyperbee.Migrations.Providers.DynamoDB

The DynamoDB provider for [Hyperbee.Migrations](https://github.com/Stillpoint-Software/hyperbee.migrations) -- a versioned, journaled migration framework for .NET. Built on `AWSSDK.DynamoDBv2`.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.DynamoDB
```

## Quick start

```csharp
using Amazon.DynamoDBv2;
using Hyperbee.Migrations.Providers.DynamoDB;

var builder = WebApplication.CreateBuilder( args );

builder.Services.AddSingleton<IAmazonDynamoDB>( _ => new AmazonDynamoDBClient() );
builder.Services.AddDynamoDBMigrations( options => options.TableName = "myapp_migrations" );

var app = builder.Build();

await app.Services
    .GetRequiredService<DynamoDBMigrationRunner>()
    .RunAsync( app.Lifetime.ApplicationStopping );

app.Run();
```

A migration runs `.pql` scripts through `DynamoDBResourceRunner`:

```csharp
[Migration( 1000 )]
public class CreateUsers( DynamoDBResourceRunner<CreateUsers> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.StatementsFromAsync( "statements.pql", cancellationToken );
}
```

A table statement carries the JSON parameters of the matching AWS API call:

```
CREATE TABLE users {
  "AttributeDefinitions": [{ "AttributeName": "id", "AttributeType": "S" }],
  "KeySchema": [{ "AttributeName": "id", "KeyType": "HASH" }],
  "BillingMode": "PAY_PER_REQUEST"
};
```

Put the script in `Resources/1000-CreateUsers/`, mark it `<EmbeddedResource>`, and name the folder once per assembly:

```csharp
[assembly: ResourceLocation( "Acme.App.Migrations.Resources" )]
```

## Before you write migrations

- **A failed migration is not rolled back.** The next run stops with `MigrationInterruptedException` until you have checked the tables, so keep each migration small.
- **Table names are shared by the whole AWS account and region.** Give each application its own `TableName` for the ledger.

## Documentation

For configuration reference, resource layout and operational guidance, see:

**https://stillpoint-software.github.io/hyperbee.migrations/dynamodb.html**
