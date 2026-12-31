---
layout: default
title: Squashing Migrations
description: "Collapse a long migration history into one migration with the squash CLI: fleet manifest, review, safety checks, and recovery."
section: Maintaining migrations
nav_order: 1
---

# Squashing Migrations

**Audience:** maintainers and DBAs of services that ship Hyperbee.Migrations
v3.0+ and want to compact a long migration history into a single
fast-applying migration.

**TL;DR:** when fresh-environment provisioning starts to feel slow because
the migration ledger has accumulated many entries, a squash compresses a
contiguous range into one synthetic migration whose body recreates the
equivalent end state. Mature environments auto-mark the squash without
running its body; fresh installs run it once. **Every provider (Aerospike,
Cassandra, Couchbase, DynamoDB, MongoDB, MySQL, OpenSearch, Postgres, SQL Server, SQLite) ships squash codegen** --
being able to squash every provider is the proof that the strategy
abstraction is correct.

---

## When to squash

Use a squash when **one of the following is true**:

- A fresh-environment provision (CI ephemeral, new tenant, recovery
  rehearsal) takes more than ~30 seconds running the historical migration
  set, **and** the migrations you'd compress have been deployed to all
  registered fleet environments.
- The migration ledger has more than ~50 rows that pre-date the most recent
  meaningful schema change.
- A particular migration's individual body is expensive (e.g., long-running
  data backfill) and re-running it on every fresh provision is no longer
  necessary because the equivalent state can be expressed in DDL.

**Before you start, check that:**

- Every registered environment has applied the migrations that you want to replace. The fleet check refuses
  an environment that is partway through the range, so bring it forward first.
- Every environment runs v3. If you still use v2, follow the
  [upgrade guide](https://github.com/Stillpoint-Software/hyperbee.migrations/blob/main/docs/guides/upgrading-from-v2.md)
  first.

## Authoring a squash

This section uses Postgres as the example. For the package, the command, and the
manifest settings of your database, see its page: [Aerospike](aerospike/squash.html), [Cassandra](cassandra/squash.html),
[Couchbase](couchbase/squash.html), [DynamoDB](dynamodb/squash.html), [MongoDB](mongodb/squash.html), [MySQL](mysql/squash.html),
[OpenSearch](opensearch/squash.html), [PostgreSQL](postgresql/squash.html), [SQL Server](sqlserver/squash.html), or
[SQLite](sqlite/squash.html).

> The CLI is not published as a NuGet tool. Build it from the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):
> `dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash ...`. The examples on this page write that as
> `hyperbee-migrations squash ...`.

### 1. Verify all fleet members are at-or-past the upper bound

The `hyperbee-migrations squash` CLI runs this check automatically
when you supply a fleet manifest, but you can also probe manually:

```sql
-- Postgres: highest applied version per environment
SELECT MAX(CAST(SPLIT_PART(record_id, '.', 2) AS bigint)) AS max_version
FROM migration.ledger
WHERE record_id ~ '^record\.\d+\.';
```

Every registered environment must report `max_version >= upper_bound`. If
any returns a value strictly inside `[lower_bound, upper_bound)` the squash
CLI raises `MidRangeFleetException` at generation time.

### 2. Write the fleet manifest

```yaml
fleet:
  - name: prod
    connection: ${POSTGRES_PROD_CONNECTION}
    topology:
      schema-name: migration
      table-name: ledger
  - name: staging
    connection: ${POSTGRES_STAGING_CONNECTION}
  - name: qa
    connection: ${POSTGRES_QA_CONNECTION}

squash-overrides:
  accept-stranding:
    - environment: qa
      ticket-id: FLEET-1234
      owner: ops@example.com
      reason: "QA cluster is being rebuilt this quarter; no need to deploy here."
      expires: 2026-06-01
```

- `topology` names the ledger of that environment. Set it if the ledger does not
  have the default name. The keys are on your provider's squash page.
- `connection` supports `${ENV_VAR}` substitution from the process
  environment.
- `accept-stranding` lists environments that intentionally aren't expected
  to deploy this squash. Each entry requires a ticket-id (3-64 alphanumeric
  + dash + underscore), an owner, a reason >= 20 chars, and an expiry within
  90 days (default 30 if omitted).

### 3. Run the squash CLI

```bash
hyperbee-migrations squash \
  --provider postgres \
  --connection "Host=prod-db;Database=app;Username=ops;Password=secret" \
  --range 1000-1500 \
  --output ./squash-out \
  --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
  --scan-source ./src/MyApp.Migrations \
  --fleet-manifest ./fleet.yml
```

`--scan-source <path>` (the Roslyn data-op annotation scan) and
`--fleet-manifest <fleet.yml>` (the fleet readiness gate) are both
required by default. To bypass either deliberately, pass `--no-scan="<reason>"` or
`--no-fleet-manifest="<reason>"` (reason >= 20 chars; logged).

The CLI, using Postgres as the example:

1. Loads the fleet manifest and runs the readiness check (refuses on
   mid-range members).
2. Captures the operator's live topology signature (server major +
   extensions + locale + encoding).
3. Builds two databases in ephemeral `postgres:<major>-alpine` containers,
   through the `IMigrationHost` in your migration assembly: one with the
   migrations before the range, and one that also has the range. Dumps both
   with `pg_dump --schema-only`.
4. Writes the statements that the range added, and a `setval(...)` for each
   sequence that it moved. A range that alters or drops something from an
   earlier migration is refused, and so is `CREATE INDEX CONCURRENTLY`.
5. Applies the result to a new database and compares it with the original
   migrations. If they differ, the command fails and writes nothing.
6. Emits three artifacts in `--output`:
   - `<name>.sql` -- the canonical squash content.
   - `<name>.metadata.json` -- sidecar metadata with topology, fleet versions, overrides, generation timestamp.
   - `<name>.summary.md` -- human-readable summary + per-statement diagnostics.

For SQLite, steps 3 to 5 use temp files instead of a container and read
`sqlite_schema` instead of running `pg_dump`. See
[Squash SQLite migrations](sqlite/squash.html).

For Cassandra, the file is `<name>.cql`. See
[Cassandra](cassandra/squash.html).

For DynamoDB, the containers run DynamoDB Local and the file is `<name>.pql`. See
[DynamoDB](dynamodb/squash.html).

For MySQL, steps 3 to 5 read `SHOW CREATE` statements. See
[MySQL](mysql/squash.html).

For SQL Server, DacFx computes the difference in steps 3 to 5. See
[SQL Server](sqlserver/squash.html).

### 4. Author the squash migration class

The generated file is the body of a new migration. Embed it in the folder of that
migration, here `Resources/1501-Squash_1500/Squash_1500.sql`, and list the versions
that it replaces:

```csharp
[Migration( 1501, Replaces = new long[] { 1000, 1200, 1500 } )]
public class Squash_1500( PostgresResourceRunner<Squash_1500> runner ) : Migration
{
    // Runs only on a new database. A database that already has every
    // replaced version records the squash without running it.
    public override Task UpAsync( CancellationToken cancellationToken = default )
        => runner.SqlFromAsync( "Squash_1500.sql", cancellationToken );
}
```

- **Version:** use a new one, above every version it replaces and below the
  next migration that you keep. A squash cannot replace its own version.
- **`Replaces`:** list every version from the "Replaces" line of
  `<name>.summary.md`. The runner needs the exact list, because after step 5
  the original classes are gone.
- **`ReplacesRange = "1000-1500"`:** a shorter form for a squash whose
  originals stay in the assembly. It stands for the migrations between its
  ends, and gaps in the numbering are fine. If it finds none, the runner stops
  with `MigrationLoadException` before it runs anything.

### 5. Remove the originals

After the squash runs on an empty database and every environment has applied
it, delete the source files of the migrations in the range. The squash CLI's
`--remove-originals` flag does this. It is **dry-run by default**: it lists
what it would delete and changes nothing unless you also pass
`--confirm-delete`. It requires `--migrations-root <path>`, the root of the
migration source files. `--regenerate` rewrites the files instead of deleting
them. If you need the originals back, they are in your version control.

Until you delete them, a new database runs the originals and only records the
squash. After you delete them, the runner decides from the ledger:

| The ledger has | What the runner does |
|---|---|
| none of the replaced versions | runs the squash |
| all of them | records the squash and does not run it |
| only some of them | stops with [`MidRangeSquashException`](squash-safety.html#recovering-from-midrangesquashexception) |

The runner finds a deleted migration by the version in its ledger id. With
your own `IMigrationConventions`, implement
[`GetVersion`](advanced.html#custom-conventions) so that it can.

## See also

- [Squash Safety and Recovery](squash-safety.html): what to review, and what to do when a squash is refused
- [Squash Command](squash-command.html): the command line
- [How Squash Works](squash-internals.html): how each provider reads its schema
- [Upgrade guide v2 -> v3](https://github.com/Stillpoint-Software/hyperbee.migrations/blob/main/docs/guides/upgrading-from-v2.md)
- [Resource migrations](resource-migrations.html) -- the script form squash bodies use
- [Multi-provider hosts](multi-provider-hosts.html)
