# Hyperbee.MigrationRunner.Sqlite

Command-line migration runner for SQLite. Loads migration assemblies at runtime and executes pending migrations against a database file.

## Prerequisites

- .NET 11 SDK (the runner targets net11.0 and net10.0)

SQLite itself ships with the runner, so there is no server to install.

## Configuration

Configure via `appsettings.json`, environment variables or command-line arguments:

| Key | Description | Default |
|-----|-------------|---------|
| `Sqlite:ConnectionString` | SQLite connection string, e.g. `Data Source=app.db` | |
| `Migrations:TableName` | Table for migration records | `migration_ledger` |
| `Migrations:ReplacesName` | Table for the versions a squash replaces | `migration_ledger_replaces` |
| `Migrations:Lock:Enabled` | Take the lock before running | `true` |
| `Migrations:Lock:Name` | Table for the lock | `migration_ledger_lock` |
| `Migrations:Lock:MaxLifetime` | Seconds that the lock of a dead runner blocks the next one | `3600` |
| `Migrations:FromPaths` | Assembly file paths to load migrations from | the sample |
| `Migrations:FromAssemblies` | Assembly names to load migrations from | |

SQLite creates the database file if none exists at that path, so check the path before the first run.

## Running locally

Build the sample, then run it against a new file:

```bash
dotnet build ../samples/Hyperbee.Migrations.Sqlite.Samples
dotnet run --framework net10.0 -- --connection "Data Source=sample.db"
```

## Running with Docker

The image contains the runner and the sample. Mount a volume for the database, so it outlives the container:

```bash
docker build -t sqlite-migrations -f Dockerfile ../..
docker run --rm -v app-data:/data \
    -e "Sqlite__ConnectionString=Data Source=/data/app.db" \
    -e "Migrations__FromPaths__0=./Hyperbee.Migrations.Sqlite.Samples.dll" \
    sqlite-migrations
```

## CLI arguments

| Flag | Description |
|------|-------------|
| `-f`, `--file` | Migration assembly paths |
| `-a`, `--assembly` | Migration assembly names |
| `-p`, `--profile` | Migration profiles |
| `-t`, `--table` | Table for migration records |
| `-cs`, `--connection` | SQLite connection string |

## Exit code

The runner exits with 0 when it finishes and 1 when a migration fails or the configuration is unusable. If another runner holds the lock, it logs a warning, skips the run and exits with 0.
