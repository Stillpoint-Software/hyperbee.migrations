---
layout: default
title: DynamoDB Provider
nav_label: DynamoDB
description: "Set up the DynamoDB provider: client registration, options, table and PartiQL scripts, failed migrations, locking, and squash."
section: Providers
nav_order: 2
---

# DynamoDB Provider

The `Hyperbee.Migrations.Providers.DynamoDB` package provides Amazon DynamoDB support for Hyperbee Migrations, built on `AWSSDK.DynamoDBv2`. Migrations are `.pql` scripts that create and change tables and items, or code migrations that use the AWS client. For cross-cutting concepts like profiles, cron, and journaling, see [Concepts](concepts.html).

> **A failed migration is not rolled back.** DynamoDB cannot undo a table change. See [When a migration fails](#when-a-migration-fails).

## Installation

```shell
dotnet add package Hyperbee.Migrations.Providers.DynamoDB
```

## Configuration

Register an `IAmazonDynamoDB`, then the migrations:

```csharp
services.AddSingleton<IAmazonDynamoDB>( _ => new AmazonDynamoDBClient() );

services.AddDynamoDBMigrations( options =>
{
    options.TableName = "myapp_migrations";
    options.Assemblies.Add( typeof( CreateUsers ).Assembly );
} );
```

Then resolve the runner and run it:

```csharp
var runner = app.Services.GetRequiredService<DynamoDBMigrationRunner>();
await runner.RunAsync( cancellationToken );
```

### Provider options

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| TableName | string | "migration_ledger" | Table holding one item per applied migration, and the lock. |
| LockName | string | "ledger_lock" | Key of the lock item in that table. |
| LockingEnabled | bool | true | Take the lock before running. Turn off only for tests that own their database. |
| LockMaxLifetime | TimeSpan | 1 hour | How long the lock of a dead runner blocks the next one. A running migration renews it. |

**Give each application its own `TableName`.** Table names are shared by everything in an AWS account and region. Two applications with the same ledger table would share a lock and read each other's records.

### Connection strings

The standalone runner and the squash CLI take a connection string. `DynamoDBClientFactory.Create` turns the same string into a client in your own code. Every key is optional:

| Key | Meaning |
|-----|---------|
| `Region` | AWS region, such as `us-east-1` |
| `ServiceUrl` | Address to use instead of AWS, such as `http://localhost:8000` for DynamoDB Local |
| `Profile` | Named profile from your AWS configuration files |
| `AccessKey`, `SecretKey` | Fixed credentials. DynamoDB Local accepts any value |

Whatever you leave out comes from the usual AWS places, such as environment variables or the role of the machine.

## Resource layout

A migration's resources live in a folder named `{version}-{ClassName}`:

```
Resources/
  1000-CreateUsers/
    statements.pql
    users/
      admin.json
```

Mark each file `EmbeddedResource` in the project file, and tell the resource runner where the folder is, once per assembly:

```csharp
using Hyperbee.Migrations.Resources;

[assembly: ResourceLocation( "Acme.App.Migrations.Resources" )]
```

## Statement format

DynamoDB has a language for items (PartiQL) but none for tables. A table statement therefore names the operation and the table, and carries the parameters of the matching AWS API call as JSON:

```
-- CreateTable
CREATE TABLE users {
  "AttributeDefinitions": [{ "AttributeName": "id", "AttributeType": "S" }],
  "KeySchema": [{ "AttributeName": "id", "KeyType": "HASH" }],
  "BillingMode": "PAY_PER_REQUEST"
};

-- UpdateTable
UPDATE TABLE users {
  "AttributeDefinitions": [{ "AttributeName": "email", "AttributeType": "S" }],
  "GlobalSecondaryIndexUpdates": [{
    "Create": {
      "IndexName": "by_email",
      "KeySchema": [{ "AttributeName": "email", "KeyType": "HASH" }],
      "Projection": { "ProjectionType": "ALL" }
    }
  }]
};

-- UpdateTimeToLive
UPDATE TIME TO LIVE users { "AttributeName": "expires_on", "Enabled": true };

-- DeleteTable
DROP TABLE old_users;

-- PartiQL
INSERT INTO "users" VALUE { 'id': '1', 'email': 'admin@example.com' };
UPDATE "users" SET email = 'root@example.com' WHERE id = '1';
DELETE FROM "users" WHERE id = '1';
```

- **The parameters are the ones in the [AWS API reference](https://docs.aws.amazon.com/amazondynamodb/latest/APIReference/API_CreateTable.html).** A misspelled one stops the migration.
- **Each table statement waits until DynamoDB has finished it.** Building an index on a large table can take hours. There is no time limit unless you pass one.
- **A table statement whose work is done is passed over**: a table or index that already exists or is already gone, or a time to live that is already set. `CREATE TABLE` does not compare the existing table with yours.
- **PartiQL statements are sent as they are.** An `INSERT` fails if the item exists.
- **DynamoDB makes one index change at a time**, so write one `UPDATE TABLE` for each index you add or remove.

## Resource migration example

`StatementsFromAsync` runs the scripts you name, in that order. `DocumentsFromAsync` writes every `.json` file in a folder to the table of the same name, one item per file, and replaces an item with the same key.

```csharp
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

## Code migration example

Inject `IAmazonDynamoDB` when the work needs control flow:

```csharp
[Migration( 2000 )]
[DataMigration]
public class SeedUsers( IAmazonDynamoDB client ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => client.PutItemAsync( "users", new Dictionary<string, AttributeValue>
        {
            ["id"] = new( "1" ),
            ["email"] = new( "admin@example.com" )
        }, cancellationToken );
}
```

## When a migration fails

Everything that ran before the error stays. To keep that from going unnoticed, the runner marks a migration as in progress before it starts, and clears the mark when it is done. If the mark is still there, the next run stops with `MigrationInterruptedException`.

To recover, finish or undo the work by hand and follow [Troubleshooting](troubleshooting.html#symptom-migrationinterruptedexception).

- **Change one thing per migration.** Then a failure leaves little to repair.
- **Mark a script that has only table statements `[StructuralOnly]`.** The next run then starts an interrupted migration again, and the statements that are done are passed over.

## Long-running migrations

A migration may change a large table in small batches for as long as it needs. This one gives every item a `full_name`, one page of a scan at a time:

```csharp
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
- **To continue a migration that was stopped, set `ForceResume = true` for one run.** Finished items stay, so write the migration to skip them, as this one does.
- **A canceled run does not throw.** `RunAsync` logs an error and returns, so check the ledger if your deployment depends on the result.

## Locking semantics

The lock is one item with an owner and an expiry time in the ledger table.

- **Taking the lock is one conditional write.** Two runners that both find it free, or expired, cannot both win.
- **Each lock has an owner.** A runner that could not renew its lock cannot release the lock of the runner that replaced it.
- **A runner that cannot get the lock skips its run.** It logs a warning and returns.
- **The lock is held until the migrations finish**, however long they take. If the runner dies, the lock expires after `LockMaxLifetime`.
- **Expiry uses the clocks of the runners**, because DynamoDB has none to compare with. Machines whose clocks differ by more than half of `LockMaxLifetime` could take a lock that is still in use, so do not set it to a few seconds.

To release a lock left by a crashed runner without waiting, confirm that no runner is active, then delete the item with the key `ledger_lock` from the ledger table.

## Ledger layout

`InitializeAsync` creates the ledger table if it does not exist, with on-demand billing. Its partition key is `record_id`. A migration's item has `run_on`, `kind`, and where they apply `checksum` and `replaces`. The lock item has `owner`, `locked_on` and `release_on`.

A run needs these permissions on the ledger table: `DescribeTable`, `CreateTable`, `GetItem`, `BatchGetItem`, `Scan`, `PutItem`, `UpdateItem` and `DeleteItem`. If you create the table yourself, `CreateTable` is not needed. Your migrations need whatever their own statements require. Table statements also use `DescribeTable`, and `UPDATE TIME TO LIVE` uses `DescribeTimeToLive`.

## Squash support

Reference `Hyperbee.Migrations.Providers.DynamoDB.Squash` from the migration project, then run the CLI. See [Squashing Migrations](squashing-migrations.html).

```shell
hyperbee-migrations squash --provider dynamodb \
    --connection "Region=us-east-1" \
    --range 1000-3000 --name Squash_3000 \
    --assembly ./bin/Release/net10.0/Acme.App.Migrations.dll \
    --scan-source ./ --fleet-manifest ./fleet.yml --output ./Resources
```

The CLI builds the tables in DynamoDB Local containers, so it needs Docker. It writes a `.pql` script with the difference between the tables before the range and after it, runs that script on another empty database, and refuses the squash if the tables do not match.

- **Create the client from the connection string that your `IMigrationHost` receives**, with `DynamoDBClientFactory.Create( context.ConnectionString )`. A call to any other address is stopped before it is sent, so a squash cannot reach your AWS account.
- **Items are not carried.** The summary names each table that the range added items to. If a new environment needs them, write them in a `[DataMigration]` after the squash.
- **Some changes are refused**, because DynamoDB cannot make them in place: a different key schema, a different time to live attribute, or different tags or local indexes on a table that an earlier migration created. Start the range at or before the migration that creates the table.
- **Migrations that use features DynamoDB Local lacks cannot be squashed**, such as global table replicas, point-in-time recovery, or tags set by a separate call. Leave them out of the range.
- **Encryption, table class, warm throughput, tags and resource policies come from the requests** that your migrations send, because DynamoDB Local does not store them.

If the ledger table is not `migration_ledger`, name it in the fleet manifest:

```yaml
fleet:
  - name: production
    connection: "Region=us-east-1"
    topology:
      table-name: myapp_migrations
```

## Production deployment

Run migrations inside the application, before it starts serving requests, or as a separate step with the standalone runner, [`runners/Hyperbee.MigrationRunner.DynamoDB`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/Hyperbee.MigrationRunner.DynamoDB). It exits with code 1 if a migration fails, so a deployment script can stop. See [Runners](runners.html).

## Samples

[`runners/samples/Hyperbee.Migrations.DynamoDB.Samples`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.DynamoDB.Samples) is a complete migration project: a script that creates tables, a script that adds an index and a time to live, and a code migration that seeds items.
