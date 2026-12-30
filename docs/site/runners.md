---
layout: default
title: Runners
description: "Run migrations inside your application or with a standalone runner. Covers settings, command-line flags, exit codes, and Docker."
nav_order: 7
---

# Runners

## Running Migrations -- Two Approaches

### 1. In-Process

Run migrations at application startup as part of your app's initialization:

```csharp
var runner = app.Services.GetRequiredService<MigrationRunner>();
await runner.RunAsync(cancellationToken);
```

Best for: development, simple deployments, applications that own their database.

> If your host registers more than one provider (e.g. PostgreSQL + MongoDB), see
> [Multi-Provider Hosts](multi-provider-hosts.html). Resolving the base
> `MigrationRunner` type in a multi-provider host throws -- resolve the typed
> subclass (`PostgresMigrationRunner`, `MongoDBMigrationRunner`, etc.) instead.

### 2. Standalone Runner

A dedicated console application that runs migrations independently. The project
includes reference runners under `runners/` for every provider.

Best for: CI/CD pipelines, Docker-based deployments, separation of concerns.

## Runner Configuration

All standalone runners share the same `appsettings.json` structure:

```json
{
  "Migrations": {
    "FromPaths": ["path/to/migrations.dll"],
    "FromAssemblies": [],
    "Lock": {
      "Enabled": true,
      "Name": "migration_lock",
      "MaxLifetime": 3600
    }
  }
}
```

### Assembly Discovery

Migrations are discovered from multiple sources, and all sources are merged:

- **FromPaths** -- loads DLLs by file path. Useful when migration assemblies are
  deployed alongside the runner.
- **FromAssemblies** -- loads by assembly name. Useful when assemblies are already
  on the probing path.
- **options.Assemblies** -- adds assemblies directly in code during DI registration.

## MigrationRunner Options

| Option | Description |
|--------|-------------|
| Direction | `Up` (default) or `Down` |
| Profiles | List of active profiles to run |
| ToVersion | Stop at a specific migration version |
| LockingEnabled | Take the distributed lock before running. On by default |

## CLI Reference

### Shared Flags (All Runners)

| Flag | Long Form | Description |
|------|-----------|-------------|
| `-f` | `--file` | Migration assembly paths (repeatable) |
| `-a` | `--assembly` | Migration assembly names (repeatable) |
| `-p` | `--profile` | Active profiles |
| `-cs` | `--connection` | Database connection string |

### Provider-Specific Flags

| Flag | Long Form | Provider | Description |
|------|-----------|----------|-------------|
| `-n` | `--namespace` | Aerospike | Namespace |
| `-s` | `--set` | Aerospike | Migration set |
| `-b` | `--bucket` | Couchbase | Bucket name |
| `-s` | `--scope` | Couchbase | Scope name |
| `-c` | `--collection` | Couchbase | Collection name |
| `-usr` | `--user` | Couchbase | Username |
| `-pwd` | `--password` | Couchbase | Password |
| `-d` | `--database` | MongoDB | Database name |
| `-v` | `--collection` | MongoDB | Collection name |
| `-s` | `--schema` | Postgres | Schema name |
| `-t` | `--table` | Postgres, SQLite | Table name |
| `-u` | `--user` | OpenSearch | Username |
| | `--password` | OpenSearch | Password |
| | `--auth-mode` | OpenSearch | How to sign in |
| | `--ledger`, `--lock` | OpenSearch | Ledger index and lock index |

**Note:** The `-s` flag has different meanings per provider. The OpenSearch runner has more flags than this table shows. For the settings file and flags of each runner, see the reference page of [your provider](providers.html).

### Exit Codes

The SQLite runner exits with code 1 when a migration fails or the configuration
is unusable. The other runners log the failure and still exit with 0, so a
pipeline that uses one of them has to check its log.

## Docker Support

Each runner includes a Dockerfile for containerized execution:

```bash
docker build -t my-migrations -f runners/Hyperbee.MigrationRunner.Postgres/Dockerfile .
docker run -e "Postgresql__ConnectionString=..." my-migrations
```

Environment variables override `appsettings.json` using the standard .NET
double-underscore convention. For example, `Migrations__Lock__Enabled=true`
overrides the `Lock.Enabled` setting in configuration.

## Squash CLI

The `hyperbee-migrations` CLI (built from `runners/Hyperbee.Migrations.Cli`)
is a separate operator-facing executable for generating + recovering
squash migrations. It is independent from the per-provider runner
containers above.

> The CLI is not published as a NuGet tool. Build it from the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):
> `dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash ...`. The examples on this page write that as
> `hyperbee-migrations squash ...`.

```bash
# Generate a squash migration that subsumes versions 1000-2000
hyperbee-migrations squash \
    --provider postgres \
    --connection "Host=...;Database=...;Username=...;Password=..." \
    --range 1000-2000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --fleet-manifest ./fleet.yaml

# Recover from a mid-range squash state (last-resort escape hatch)
hyperbee-migrations recover from-mid-range \
    --env my-env-name \
    --squash-version 2000 \
    --missing-versions 1500,2000 \
    --connection "Host=...;Database=...;Username=...;Password=..." \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --token <deterministic-token-from-MidRangeSquashException> \
    --ticket-id <3-64-alphanumeric-id> \
    --reason "detailed prose describing why"
```

The squash verb supports every provider. See
[Squashing migrations](squashing-migrations.html) for the full workflow.
