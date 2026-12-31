# Hyperbee.MigrationRunner.Cassandra

Command-line migration runner for Cassandra and ScyllaDB. Loads migration assemblies at runtime and executes pending migrations.

## Prerequisites

- .NET 11 SDK (the runner targets net11.0 and net10.0)
- A Cassandra 4.0 or ScyllaDB cluster, or later

## Configuration

Configure via `appsettings.json`, environment variables or command-line arguments:

| Key | Description | Default |
|-----|-------------|---------|
| `Cassandra:ConnectionString` | Where to connect: `Contact Points`, `Port`, `Username`, `Password`, `Ssl` | |
| `Migrations:Keyspace` | Keyspace for migration records and the lock | `migration` |
| `Migrations:TableName` | Table for migration records | `ledger` |
| `Migrations:Lock:Enabled` | Take the lock before running | `true` |
| `Migrations:Lock:Name` | Table for the lock | `ledger_lock` |
| `Migrations:Lock:MaxLifetime` | Seconds that the lock of a dead runner blocks the next one | `3600` |
| `Migrations:FromPaths` | Assembly file paths to load migrations from | the sample |
| `Migrations:FromAssemblies` | Assembly names to load migrations from | |

Separate several contact points with commas. Do not put a password in `appsettings.json`.

## Running locally

Start Cassandra, build the sample, then run it when Cassandra accepts connections, which takes about a minute:

```bash
docker run -d -p 9042:9042 cassandra:5.0
dotnet build ../samples/Hyperbee.Migrations.Cassandra.Samples
dotnet run --framework net10.0 -- --connection "Contact Points=127.0.0.1"
```

## Running with Docker

The image contains the runner and the sample:

```bash
docker build -t cassandra-migrations -f Dockerfile ../..
docker run --rm \
    -e "Cassandra__ConnectionString=Contact Points=cassandra-1,cassandra-2;Username=migrator;Password=..." \
    -e "Migrations__FromPaths__0=./Hyperbee.Migrations.Cassandra.Samples.dll" \
    cassandra-migrations
```

## CLI arguments

| Flag | Description |
|------|-------------|
| `-f`, `--file` | Migration assembly paths |
| `-a`, `--assembly` | Migration assembly names |
| `-p`, `--profile` | Migration profiles |
| `-k`, `--keyspace` | Keyspace for migration records and the lock |
| `-t`, `--table` | Table for migration records |
| `-cs`, `--connection` | Connection string |

## Exit code

The runner exits with 0 when it finishes and 1 when a migration fails or the configuration is unusable. If another runner holds the lock, it logs a warning, skips the run and exits with 0.
