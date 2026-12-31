# Hyperbee.MigrationRunner.DynamoDB

Command-line migration runner for DynamoDB. Loads migration assemblies at runtime and executes pending migrations.

## Prerequisites

- .NET 11 SDK (the runner targets net11.0 and net10.0)
- AWS credentials that may create and change tables, or a DynamoDB Local container

## Configuration

Configure via `appsettings.json`, environment variables or command-line arguments:

| Key | Description | Default |
|-----|-------------|---------|
| `DynamoDB:ConnectionString` | Where to connect: `Region`, `ServiceUrl`, `Profile`, `AccessKey`, `SecretKey` | |
| `Migrations:TableName` | Table for migration records | `migration_ledger` |
| `Migrations:Lock:Enabled` | Take the lock before running | `true` |
| `Migrations:Lock:Name` | Key of the lock item in the ledger table | `ledger_lock` |
| `Migrations:Lock:MaxLifetime` | Seconds that the lock of a dead runner blocks the next one | `3600` |
| `Migrations:FromPaths` | Assembly file paths to load migrations from | the sample |
| `Migrations:FromAssemblies` | Assembly names to load migrations from | |

Every part of the connection string is optional, and the usual AWS places supply the rest, such as `AWS_ACCESS_KEY_ID` or the role of the container. Do not put keys in `appsettings.json`. At least one part is required, so that the runner never picks an account by accident.

## Running locally

Start DynamoDB Local, build the sample, then run it:

```bash
docker run -d -p 8000:8000 amazon/dynamodb-local:3.3.2
dotnet build ../samples/Hyperbee.Migrations.DynamoDB.Samples
dotnet run --framework net10.0 -- --connection "ServiceUrl=http://localhost:8000;AccessKey=local;SecretKey=local"
```

## Running with Docker

The image contains the runner and the sample:

```bash
docker build -t dynamodb-migrations -f Dockerfile ../..
docker run --rm \
    -e "DynamoDB__ConnectionString=Region=us-east-1" \
    -e "Migrations__FromPaths__0=./Hyperbee.Migrations.DynamoDB.Samples.dll" \
    dynamodb-migrations
```

## CLI arguments

| Flag | Description |
|------|-------------|
| `-f`, `--file` | Migration assembly paths |
| `-a`, `--assembly` | Migration assembly names |
| `-p`, `--profile` | Migration profiles |
| `-t`, `--table` | Table for migration records |
| `-cs`, `--connection` | Connection string |

## Exit code

The runner exits with 0 when it finishes and 1 when a migration fails or the configuration is unusable. If another runner holds the lock, it logs a warning, skips the run and exits with 0.
