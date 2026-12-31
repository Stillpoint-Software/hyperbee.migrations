# Hyperbee.MigrationRunner.SqlServer

Command-line migration runner for SQL Server and Azure SQL. Loads migration assemblies at runtime and executes pending migrations.

## Prerequisites

- .NET 11 SDK (the runner targets net11.0 and net10.0)
- An existing database. The runner creates its own schema and tables in it, but not the database itself.

## Configuration

Configure via `appsettings.json`, environment variables or command-line arguments:

| Key | Description | Default |
|-----|-------------|---------|
| `SqlServer:ConnectionString` | SQL Server connection string | |
| `Migrations:SchemaName` | Schema for the tables below | `migration` |
| `Migrations:TableName` | Table for migration records | `ledger` |
| `Migrations:ReplacesName` | Table for the versions a squash replaces | `ledger_replaces` |
| `Migrations:Lock:Enabled` | Take the lock before running | `true` |
| `Migrations:Lock:Name` | Table for the lock | `ledger_lock` |
| `Migrations:Lock:MaxLifetime` | Seconds that the lock of a dead runner blocks the next one | `3600` |
| `Migrations:FromPaths` | Assembly file paths to load migrations from | the sample |
| `Migrations:FromAssemblies` | Assembly names to load migrations from | |

Keep the password out of `appsettings.json`. Set `SqlServer__ConnectionString` in the environment, or use .NET user secrets.

## Running locally

Build the sample, then run it:

```bash
dotnet build ../samples/Hyperbee.Migrations.SqlServer.Samples
dotnet run --framework net10.0 -- --connection "Server=localhost;Database=sample;Integrated Security=true;TrustServerCertificate=true"
```

`TrustServerCertificate=true` is for a local server with a self-signed certificate. Leave it out elsewhere.

## Running with Docker

The image contains the runner and the sample:

```bash
docker build -t sqlserver-migrations -f Dockerfile ../..
docker run --rm \
    -e "SqlServer__ConnectionString=..." \
    -e "Migrations__FromPaths__0=./Hyperbee.Migrations.SqlServer.Samples.dll" \
    sqlserver-migrations
```

## CLI arguments

| Flag | Description |
|------|-------------|
| `-f`, `--file` | Migration assembly paths |
| `-a`, `--assembly` | Migration assembly names |
| `-p`, `--profile` | Migration profiles |
| `-s`, `--schema` | Schema for the ledger and lock tables |
| `-t`, `--table` | Table for migration records |
| `-cs`, `--connection` | SQL Server connection string |

## Exit code

The runner exits with 0 when it finishes and 1 when a migration fails or the configuration is unusable. If another runner holds the lock, it logs a warning, skips the run and exits with 0.
