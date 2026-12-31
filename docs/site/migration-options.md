---
layout: default
title: Migration Options
description: "The options that every Hyperbee.Migrations provider shares: assemblies, profiles, direction, target version, locking, and recovery."
section: Reference
nav_order: 2
---

# Migration Options

Set options in the call that registers the provider:

```csharp
services.AddPostgresMigrations( options =>
{
    options.Assemblies.Add( typeof( CreateUsers ).Assembly );
    options.Profiles.Add( "development" );
} );
```

Every provider has these options:

| Option | Type | Default | Description |
|--------|------|---------|-------------|
| `Assemblies` | `IList<Assembly>` | the assembly that registers the provider | Where to look for migrations. |
| `Profiles` | `IList<string>` | empty | The active [profiles](concepts.html#profiles). |
| `Direction` | `Direction` | `Up` | `Up` applies migrations. `Down` undoes them. |
| `ToVersion` | `long` | `0`, no limit | The last version to run. `Up` runs nothing above it, and `Down` undoes nothing below it. |
| `LockingEnabled` | `bool` | `true` | Take the [lock](locking.html) before running. |
| `ForceResume` | `bool` | `false` | Run a migration again after an [interrupted run](troubleshooting.html#symptom-migrationinterruptedexception). Use it for one run. |
| `EnvironmentName` | `string` | `null` | A name for this environment. It is used in the recovery token of a [squash](squashing-migrations.html). |
| `Conventions` | `IMigrationConventions` | built in | How [record IDs](advanced.html#custom-conventions) are made. |
| `MigrationActivator` | `IMigrationActivator` | built in | How [migration classes](advanced.html#custom-migration-activator) are created. |
| `ChecksumStrategy` | `IChecksumStrategy` | built in | How the checksum in each ledger record is computed. |

## Provider options

Each provider adds options for its ledger, its lock, and its connection. See the reference page for
[Aerospike](aerospike/reference.html), [Cassandra](cassandra/reference.html), [Couchbase](couchbase/reference.html), [DynamoDB](dynamodb/reference.html), [MongoDB](mongodb/reference.html), [MySQL](mysql/reference.html),
[OpenSearch](opensearch/reference.html), [PostgreSQL](postgresql/reference.html), [SQL Server](sqlserver/reference.html), or [SQLite](sqlite/reference.html).
