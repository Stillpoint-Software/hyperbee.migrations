---
layout: default
title: Concepts
description: "How Hyperbee.Migrations works: migration classes, versions, direction, journaling, profiles, distributed locking, and the record store."
nav_order: 2
---

# Concepts

This page covers the core concepts of the Hyperbee.Migrations framework. Understanding these
ideas will help you design, organize, and run database migrations effectively.

## What is a Migration?

A migration is a versioned C# class that describes a database change. Each migration inherits
from the `Migration` base class and implements an `UpAsync` method that performs the change.
An optional `DownAsync` method can undo the change if rollback support is needed.

Migrations are discovered automatically via reflection, ordered by version number, and
executed sequentially. Once a migration has been executed, it is recorded in a store and
will not run again on subsequent executions.

```csharp
[Migration(1)]
public class CreateUsersTable : Migration
{
    public override async Task UpAsync(CancellationToken cancellationToken = default)
    {
        // apply the change
    }

    public override async Task DownAsync(CancellationToken cancellationToken = default)
    {
        // undo the change (optional)
    }
}
```

## Migration Types

Hyperbee.Migrations supports two approaches for defining migrations.

### Code Migrations

Code migrations use C# directly. Database clients are injected through the constructor,
giving you full flexibility, type safety, and testability.

```csharp
[Migration(3000)]
public class SeedData : Migration
{
    private readonly NpgsqlDataSource _dataSource;

    public SeedData(NpgsqlDataSource dataSource)
    {
        _dataSource = dataSource;
    }

    public override async Task UpAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var cmd = new NpgsqlCommand(
            "INSERT INTO users (name) VALUES (@name) ON CONFLICT DO NOTHING",
            connection);
        cmd.Parameters.AddWithValue("name", "Admin");
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }
}
```

### Resource Migrations

Resource migrations define changes as embedded resource files -- SQL, N1QL, AQL, or MongoDB
commands. This approach is declarative and reviewable. The files are embedded in the assembly,
so a change to a file needs a rebuild. Each provider has a specific `ResourceRunner<T>` that processes the files.

```csharp
[Migration(1000)]
public class CreateInitialSchema(PostgresResourceRunner<CreateInitialSchema> resourceRunner)
    : Migration
{
    public override async Task UpAsync(CancellationToken cancellationToken = default)
    {
        await resourceRunner.AllSqlFromAsync(cancellationToken);
    }
}
```

The resource runner discovers embedded resource files by convention based on the migration
class name and executes them in order. See the provider-specific pages for details.

## Versioning

The `[Migration(version)]` attribute assigns a numeric version to each migration. Migrations
execute in ascending version order when running Up, and descending order when running Down.

Version numbers must be unique within a project. Duplicate version numbers cause a
`DuplicateMigrationException` at startup.

Common versioning conventions include:

- **Sequential** -- `1, 2, 3` -- simple, works well for small teams
- **Timestamp-based** -- `202401150001` -- avoids conflicts in larger teams

The `ToVersion` option on `MigrationOptions` stops execution at a specific version rather
than running all available migrations:

```csharp
options.ToVersion = 2000; // stop after version 2000
```

## Direction (Up and Down)

Every migration run has a direction:

- `Direction.Up` -- executes `UpAsync` and records the migration as completed
- `Direction.Down` -- executes `DownAsync` and removes the migration record

Down migrations are optional. Only implement `DownAsync` if you need rollback capability.
Configure the direction through options:

```csharp
options.Direction = Direction.Down;
```

When running Down, migrations execute in descending version order, undoing changes from
newest to oldest.

## Idempotency

The framework is inherently idempotent. The record store tracks which migrations have
completed, and previously executed migrations are skipped on subsequent runs.

As a best practice, make individual migration code idempotent as well. This protects
against partial failures where a migration executes partway through before encountering
an error. Use patterns like:

- `IF NOT EXISTS` for DDL statements
- `ON CONFLICT DO NOTHING` for inserts
- `CREATE INDEX IF NOT EXISTS` for indexes

## Journaling

By default, every migration is journaled -- meaning it is recorded in the record store
after execution. You can disable journaling for a specific migration by setting the
`journal` parameter to `false`:

```csharp
[Migration(1000, journal: false)]
```

Non-journaled migrations run every time the runner executes. This is useful for
idempotent setup tasks that should always run, such as ensuring a baseline configuration
exists.

The `journal` parameter is the fourth positional parameter on the attribute:

```csharp
[Migration(version, startMethod, stopMethod, journal)]
```

## Profiles

Profiles let you scope migrations to specific environments. A migration with a profile
only runs when that profile is active.

```csharp
// Only runs when the "development" profile is active
[Migration(1000, null, null, true, "development")]

// Runs in staging OR production
[Migration(1000, null, null, true, "staging", "production")]
```

> **Warning:** Always pass the four arguments before the profile names. `[Migration(1000, "development")]` compiles, but it sets
> `startMethod`, not a profile. The runner then can't find a method with that name and stops with a `MigrationLoadException`. `Hyperbee.Migrations` 4.1.2 and
> earlier repeat the migration step without end instead.

Migrations with no profile always run, regardless of which profiles are active.

Activate profiles through options:

```csharp
options.Profiles.Add("development");
```

Profile matching is case-insensitive.

## Distributed Locking

When multiple application instances start simultaneously, distributed locking prevents
concurrent migration execution. Locking is on by default. Turn it off only for tests that own
their database:

```csharp
options.LockingEnabled = false;
```

Each provider implements locking at the database level using its native mechanisms. When
a lock is already held, other runners log a warning and skip execution.

The runner keeps the lock until its migrations finish, even if that takes days. If a
runner dies, its lock expires, so that it does not block future runs. Lock configuration varies by provider -- see the
provider-specific pages for details.

## Dependency Injection

Migrations support constructor injection via the .NET DI container. You can inject
database clients, loggers, configuration, or any registered service.

```csharp
[Migration(3000)]
public class SeedData : Migration
{
    private readonly IMongoClient _client;
    private readonly ILogger<SeedData> _logger;

    public SeedData(IMongoClient client, ILogger<SeedData> logger)
    {
        _client = client;
        _logger = logger;
    }

    public override async Task UpAsync(CancellationToken cancellationToken = default)
    {
        // use _client and _logger
    }
}
```

Resource runners are also injected through DI:

```csharp
public class CreateSchema(PostgresResourceRunner<CreateSchema> runner) : Migration
```

The framework uses `ActivatorUtilities.CreateInstance` to resolve migration dependencies.

## Record Store

Each provider implements the `IMigrationRecordStore` interface to track migration state.
Its main operations are:

- `InitializeAsync` -- creates the backing store (table, collection, or set) if needed
- `CreateLockAsync` -- acquires a distributed lock
- `ExistsAsync` -- checks whether a migration has been recorded
- `ReadAsync` -- reads the full record
- `WriteAsync` -- records a completed migration
- `DeleteAsync` -- removes a migration record (used during Down)

Two more, `IntersectWithAppliedAsync` and `IntersectWithSquashedAsync`, support squashing. See
[Advanced Topics](advanced.html#imigrationrecordstore-interface).

The store creates its own schema automatically on first use. Record IDs follow the
convention `record.{version}.{normalized-class-name}`, in lower case.

## Migration Attribute Reference

The `MigrationAttribute` supports several constructor overloads and a named
`Cron` property:

```csharp
// Simple -- version only
[Migration(1000)]

// With profiles
[Migration(1000, null, null, true, "development", "staging")]

// With lifecycle methods
[Migration(1000, "StartMethod", "StopMethod")]

// With lifecycle methods and journaling disabled
[Migration(1000, "StartMethod", "StopMethod", false)]

// Full: lifecycle, journaling, and profiles
[Migration(1000, "StartMethod", "StopMethod", true, "production")]

// Cron-scheduled migration (runs when due based on last execution time)
[Migration(1000, Cron = "0 2 * * *")]
```

| Parameter     | Type       | Default | Description                                      |
|---------------|------------|---------|--------------------------------------------------|
| `version`     | `long`     | --      | Unique version number (required)                 |
| `startMethod` | `string`   | `null`  | Method name for start lifecycle (legacy)         |
| `stopMethod`  | `string`   | `null`  | Method name for stop lifecycle (legacy)          |
| `journal`     | `bool`     | `true`  | Whether to record the migration after execution  |
| `profiles`    | `string[]` | `[]`    | Profiles that activate this migration            |
| `Cron`        | `string`   | `null`  | Cron expression for scheduled recurring execution|

See [Continuous Migrations](continuous-migrations.html) for detailed scheduling
and lifecycle documentation.

## Squashing migrations

Long migration chains slow down fresh-environment provisioning and clutter
source trees. **Squashing** compresses a contiguous range of historical
migrations into a single replacement migration whose body produces the same
end state. Mature environments auto-mark the squash without running its
body (the constituent migrations are already applied); fresh environments
run the squash as a baseline.

The runner reconciles per environment by comparing the ledger's
applied-version set against the squash's `Replaces` graph. Three
`MigrationRecord` fields support this:

| Field      | Purpose                                                  |
| ---------- | -------------------------------------------------------- |
| `Kind`     | `Migration`, `Squash`, `Baseline`, and two internal kinds |
| `Replaces` | `long[]` of versions the squash subsumes                 |
| `Checksum` | SHA-256 of `(typeof.FullName, Version)` -- drift gate    |

A separate squash CLI (`hyperbee-migrations squash`, built from the repository) generates the
destructive codegen from an ephemeral database (snapshot A + apply
[N..M] + snapshot B + diff). Every provider except SQL Server
ships squash codegen.

See [Squashing migrations](squashing-migrations.html) for the full operator
workflow + per-provider snapshot strategy details.
