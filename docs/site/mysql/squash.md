---
layout: default
title: Squash MySQL migrations
nav_label: Squash
description: "Replace a range of MySQL migrations with one: the squash package, the command, the fleet manifest, and what the result contains."
parent: MySQL Provider
nav_order: 3
---

# Squash MySQL migrations

A squash replaces a range of old migrations with one migration that creates the same result. [Squashing migrations](../squashing-migrations.html) explains when to squash, the safety checks, and recovery. This page has the MySQL steps.

## Before you start

Add the squash package to the project that contains your migrations:

```shell
dotnet add package Hyperbee.Migrations.Providers.MySql.Squash
```

The squash tool runs your migrations on temporary MySQL or MariaDB containers, so it needs Docker. To do that, it needs one public `IMigrationHost` in the same project:

```csharp
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.MySql;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

public class MigrationHost : IMigrationHost
{
    public Task<IServiceProvider> ConfigureAsync(
        MigrationHostContext context, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();

        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();

        services.AddSingleton( _ => new MySqlDataSource( context.ConnectionString ) );

        services.AddMySqlMigrations( options =>
        {
            options.Assemblies = [typeof( MigrationHost ).Assembly];
            context.OverrideOptions?.Invoke( options );
        } );

        return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
    }
}
```

Keep the `OverrideOptions` line. The tool uses it to stop at the end of the range.

Connect to `context.ConnectionString`, as above. If the project connects to another database, the tool stops before a migration runs. It can't see a connection that a migration opens itself.

## Create the squash

The squash tool isn't on NuGet. Run it from a clone of the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):

```shell
dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash \
    --provider mysql \
    --connection "Server=localhost;Database=app;User ID=root;Password=secret" \
    --range 1000-3000 \
    --name Squash_3000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --fleet-manifest ./fleet.yml
```

| Option | Meaning |
|--------|---------|
| `--connection` | An existing database. The tool only reads its engine, version, and collation. |
| `--range` | The first and last version to replace. |
| `--name` | The name of the output files. The default is `Squash_` and the last version. |
| `--output` | The folder for the output files. |
| `--assembly` | The compiled migration project. |
| `--scan-source` | The source of the migration project. The tool stops if a migration writes data and has neither `[DataMigration]` nor `[StructuralOnly]`. To skip the scan, pass `--no-scan="<reason>"` instead. |
| `--fleet-manifest` | Your environments. The tool stops if one of them is partway through the range. To skip the check, pass `--no-fleet-manifest="<reason>"` instead. |
| `--provider-option image=<image>` | Another Docker image for the temporary servers, such as `mariadb:11.8`. The default is your server's engine and version, such as `mysql:8.4`. |

A reason needs at least 20 characters.

The tool writes three files: `Squash_3000.sql` with the content, `Squash_3000.metadata.json`, and `Squash_3000.summary.md`. Review the summary first.

## Describe your environments

```yaml
fleet:
  - name: production
    connection: ${PRODUCTION_CONNECTION}
    topology:
      table-name: migration_ledger
```

Set `table-name` if the environment's ledger table isn't `migration_ledger`.

See [Write the fleet manifest](../squashing-migrations.html#2-write-the-fleet-manifest) for the other settings.

## What the squash contains

- **Only what the range adds or changes.** A new database runs the migrations before the range first, then the squash. If the range starts at your first migration, the file has the whole schema.
- **One engine.** A squash for MySQL doesn't fit MariaDB, nor the other way around.
- **A renamed column is dropped and added.** The summary warns you if a table has rows from before the range that lose a column this way.
- **The next automatic value of a table**, if the table has no rows.
- **Not your data.** If the range added rows, the summary lists the tables. Add rows that a new database needs in a `[DataMigration]` after the squash.
- **Not the ledger tables.** The runner creates those.

Before it writes the file, the tool applies the squash to a new database and compares the result with the original migrations. If they differ, the command fails and shows the difference.

What the tool can't squash:

- **Accounts, privileges, and the character set of the database are refused.** Create or change them outside the migrations, or leave that migration out of the range.

## Add the squash migration

Put the file in the folder of a new migration, and list the versions that it replaces. The version must be new, so it can't be one of the replaced versions:

```csharp
using Hyperbee.Migrations.Providers.MySql.Resources;

[Migration( 3001, Replaces = new long[] { 1000, 2000, 3000 } )]
public class Squash_3000( MySqlResourceRunner<Squash_3000> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "Squash_3000.sql", cancellationToken );
}
```

The file belongs in `Resources/3001-Squash_3000/Squash_3000.sql`. A database that already has every version in `Replaces` records the squash without running it.

You can delete the original migrations once every environment has applied the squash. See [Remove the originals](../squashing-migrations.html#5-remove-the-originals).

## See also

- [Squashing migrations](../squashing-migrations.html)
- [MySQL reference](reference.html)
- [Sample project with an `IMigrationHost`](https://github.com/Stillpoint-Software/hyperbee.migrations/tree/main/runners/samples/Hyperbee.Migrations.MySql.Samples)
