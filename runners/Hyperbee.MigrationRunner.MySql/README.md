# Hyperbee.MigrationRunner.MySql

Command-line migration runner for MySQL and MariaDB. Loads migration assemblies at runtime and executes pending migrations.

## Prerequisites

- .NET 11 SDK (the runner targets net11.0 and net10.0)
- An existing database. The runner creates its own tables in it, but not the database itself.

## Configuration

Configure via `appsettings.json`, environment variables or command-line arguments:

| Key | Description | Default |
|-----|-------------|---------|
| `MySql:ConnectionString` | MySQL or MariaDB connection string. It must name the database | |
| `Migrations:TableName` | Table for migration records | `migration_ledger` |
| `Migrations:ReplacesName` | Table for the versions a squash replaces | `migration_ledger_replaces` |
| `Migrations:Lock:Enabled` | Take the lock before running | `true` |
| `Migrations:Lock:Name` | Table for the lock | `migration_ledger_lock` |
| `Migrations:Lock:MaxLifetime` | Seconds that the lock of a dead runner blocks the next one | `3600` |
| `Migrations:FromPaths` | Assembly file paths to load migrations from | the sample |
| `Migrations:FromAssemblies` | Assembly names to load migrations from | |

Keep the password out of `appsettings.json`. Set `MySql__ConnectionString` in the environment, or use .NET user secrets.

## Running locally

Build the sample, then run it:

```bash
dotnet build ../samples/Hyperbee.Migrations.MySql.Samples
dotnet run --framework net10.0 -- --connection "Server=localhost;Database=sample;User ID=...;Password=..."
```

## Running with Docker

The image contains the runner and the sample:

```bash
docker build -t mysql-migrations -f Dockerfile ../..
docker run --rm \
    -e "MySql__ConnectionString=..." \
    -e "Migrations__FromPaths__0=./Hyperbee.Migrations.MySql.Samples.dll" \
    mysql-migrations
```

## CLI arguments

| Flag | Description |
|------|-------------|
| `-f`, `--file` | Migration assembly paths |
| `-a`, `--assembly` | Migration assembly names |
| `-p`, `--profile` | Migration profiles |
| `-t`, `--table` | Table for migration records |
| `-cs`, `--connection` | MySQL or MariaDB connection string |

## Exit code

The runner exits with 0 when it finishes and 1 when a migration fails or the configuration is unusable. If another runner holds the lock, it logs a warning, skips the run and exits with 0.
