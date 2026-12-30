---
layout: default
title: DynamoDB Provider
nav_label: DynamoDB
description: "Run versioned Amazon DynamoDB migrations from .NET: install the package, register the client, create tables and indexes, seed items, and write C# migrations."
section: Providers
nav_order: 2
---

# DynamoDB Provider

The DynamoDB provider creates and changes tables from short scripts, writes items from JSON files, and runs C# code that uses the AWS client. **A failed migration is not rolled back**, because DynamoDB can't undo a table change. The runner stops the next run instead. See [When a migration fails](dynamodb/reference.html#when-a-migration-fails).

## Install

```shell
dotnet add package Hyperbee.Migrations.Providers.DynamoDB
```

The package brings `AWSSDK.DynamoDBv2` with it.

## Register

Register an `IAmazonDynamoDB`, then the migrations:

```csharp
// Program.cs
using Amazon.DynamoDBv2;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.DynamoDB;
using Hyperbee.Migrations.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

[assembly: ResourceLocation( "MyApp.Resources" )]

var builder = Host.CreateApplicationBuilder( args );

builder.Services.AddSingleton<IAmazonDynamoDB>( _ => new AmazonDynamoDBClient() );

builder.Services.AddDynamoDBMigrations( options => options.TableName = "myapp_migrations" );

using var host = builder.Build();

await host.Services.GetRequiredService<DynamoDBMigrationRunner>().RunAsync();
```

- Without a host, add `IConfiguration` and logging to the container yourself.
- It finds migrations in the assembly that calls it. To use another assembly, add it with `options.Assemblies.Add( typeof( CreateUsers ).Assembly )`.
- `RunAsync` applies the migrations that this database doesn't have yet, in version order. In a web application, call it before `app.Run()`.
- `DynamoDBMigrationRunner` also works when the application [uses more than one provider](multi-provider-hosts.html).
- **Give each application its own `TableName`.** Table names are shared by everything in an AWS account and region. Two applications with the same ledger table would share a lock and read each other's records.
- To try it without AWS, start DynamoDB Local with `docker run -p 8000:8000 amazon/dynamodb-local`, and register `DynamoDBClientFactory.Create( "ServiceUrl=http://localhost:8000;AccessKey=local;SecretKey=local" )` as the client.

## Write a resource migration

A resource migration runs files that are embedded in your assembly. Put them in a folder named `Resources/{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    statements.pql
    users/
      admin.json
```

`Resources/1000-CreateUsers/statements.pql`:

```sql
CREATE TABLE users {
  "AttributeDefinitions": [{ "AttributeName": "id", "AttributeType": "S" }],
  "KeySchema": [{ "AttributeName": "id", "KeyType": "HASH" }],
  "BillingMode": "PAY_PER_REQUEST"
};
```

`Resources/1000-CreateUsers/users/admin.json`:

```json
{
  "id": "admin",
  "name": "Admin",
  "email": "admin@example.com"
}
```

The folder names the table.

The migration class runs the files:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.DynamoDB.Resources;

[Migration( 1000 )]
public class CreateUsers( DynamoDBResourceRunner<CreateUsers> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.StatementsFromAsync( "statements.pql", cancellationToken );
        await runner.DocumentsFromAsync( ["users"], cancellationToken );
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

Inject `IAmazonDynamoDB`, or any other registered service, for everything that the scripts don't cover, such as logic around commands:

```csharp
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hyperbee.Migrations;

[Migration( 2000 )]
[DataMigration]
public class AddAdminStatus( IAmazonDynamoDB client ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => client.UpdateItemAsync( new UpdateItemRequest
        {
            TableName = "users",
            Key = new() { ["id"] = new( "admin" ) },
            UpdateExpression = "SET #status = if_not_exists(#status, :status)",
            ExpressionAttributeNames = new() { ["#status"] = "status" },
            ExpressionAttributeValues = new() { [":status"] = new( "active" ) }
        }, cancellationToken );
}
```

Make the work safe to repeat, as `if_not_exists` does here.

### Change a large table in batches

A migration may change a large table in small batches for as long as it needs. This one gives every item a `full_name`, one page of a scan at a time. It expects every item to have a `first_name` and a `last_name`:

```csharp
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hyperbee.Migrations;

[Migration( 3000 )]
[DataMigration]
public class BackfillFullName( IAmazonDynamoDB client ) : Migration, IContinuousMigration
{
    private Dictionary<string, AttributeValue> _position;
    private bool _done;

    public Task<bool> StartAsync( CancellationToken cancellationToken = default ) => Task.FromResult( true );

    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var page = await client.ScanAsync(
            new ScanRequest { TableName = "users", Limit = 100, ExclusiveStartKey = _position }, cancellationToken );

        foreach ( var item in page.Items.Where( item => !item.ContainsKey( "full_name" ) ) )
        {
            try
            {
                await client.UpdateItemAsync( new UpdateItemRequest
                {
                    TableName = "users",
                    Key = new() { ["id"] = item["id"] },
                    UpdateExpression = "SET full_name = :name",
                    // Never overwrite a value that the application wrote in the meantime.
                    ConditionExpression = "attribute_not_exists(full_name) AND first_name = :first AND last_name = :last",
                    ExpressionAttributeValues = new()
                    {
                        [":name"] = new( $"{item["first_name"].S} {item["last_name"].S}" ),
                        [":first"] = item["first_name"],
                        [":last"] = item["last_name"]
                    }
                }, cancellationToken );
            }
            catch ( ConditionalCheckFailedException )
            {
            }
        }

        _position = page.LastEvaluatedKey;
        _done = _position is not { Count: > 0 };
    }

    public Task<bool> StopAsync( CancellationToken cancellationToken = default ) => Task.FromResult( _done );
}
```

- **First release an application that writes both the old attributes and the new one.** An item that an older version changes during the copy would keep no `full_name`, or an old one.
- **No other runner starts in that time.** The lock is renewed until the migrations finish.
- **To continue a migration that was stopped, set `ForceResume = true` for one run.** Finished items stay, so write the migration to skip them.
- **A canceled run doesn't throw.** `RunAsync` logs an error and returns, so check the ledger if your deployment depends on the result.

## Run it

Start the application. The first run creates the table, writes the item, and records both versions. The next run finds the records and does nothing.

To see what has run:

```shell
aws dynamodb scan --table-name myapp_migrations --projection-expression "record_id, run_on"
```

To run migrations as a separate deployment step, use the [standalone runner](dynamodb/reference.html#standalone-runner).

## Next steps

- [DynamoDB resource migrations](dynamodb/resource-migrations.html): folders, scripts, seed documents, and undo scripts.
- [DynamoDB statements](dynamodb/statements.html): every statement that a script can contain.
- [Squash DynamoDB migrations](dynamodb/squash.html): replace a long history with one migration.
- [DynamoDB reference](dynamodb/reference.html): options, configuration keys, locking, the ledger, and failures.
- [Concepts](concepts.html): versions, profiles, journaling, and cron schedules, which work the same for every provider.
