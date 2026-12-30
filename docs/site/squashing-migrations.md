---
layout: default
title: Squashing Migrations
description: "Collapse a long migration history into one migration with the squash CLI: fleet manifest, review, safety checks, and recovery."
nav_order: 15
---

# Squashing Migrations

**Audience:** maintainers and DBAs of services that ship Hyperbee.Migrations
v3.0+ and want to compact a long migration history into a single
fast-applying migration.

**TL;DR:** when fresh-environment provisioning starts to feel slow because
the migration ledger has accumulated many entries, a squash compresses a
contiguous range into one synthetic migration whose body recreates the
equivalent end state. Mature environments auto-mark the squash without
running its body; fresh installs run it once. Read the
[current limits](#current-limits) before you rely on a squash for new databases. **Every provider (Aerospike,
Couchbase, MongoDB, OpenSearch, Postgres, SQLite) ships squash codegen** --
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

**Don't squash if:**

- Any registered fleet environment hasn't yet applied the migrations you
  want to subsume -- the fleet readiness gate refuses generation in this
  state and the right move is to bring the env forward first.
- You're in the middle of a v2 -> v3 upgrade. Ship v3 to all environments
  first ([upgrade guide](https://github.com/Stillpoint-Software/hyperbee.migrations/blob/main/docs/guides/upgrading-from-v2.md));
  then squash.
- You're considering it for an environment that'll be retired soon. The
  squash creation cost amortizes over future fresh provisions; if there
  won't be any, skip it.

## Authoring a squash

This section uses Postgres as the example. For the package, the command, and the
manifest settings of your database, see its page: [Aerospike](aerospike/squash.html),
[Couchbase](couchbase/squash.html), [MongoDB](mongodb/squash.html),
[OpenSearch](opensearch/squash.html), [PostgreSQL](postgresql/squash.html), or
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

- `topology` names the ledger of that environment. Set it even when you use the
  default names, because the check does not know every provider's defaults. The
  keys are on your provider's squash page.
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
3. Spins an ephemeral `postgres:<major>-alpine` container matching the
   topology, applies the migrations through the upper bound via the
   `IMigrationHost` discovered in the migration assembly's reference
   closure, and runs `pg_dump --schema-only`.
4. Canonicalizes the dump (strips preamble, normalizes line endings,
   refuses `CREATE INDEX CONCURRENTLY`).
5. Captures `pg_sequences` last-values for a deterministic `setval(...)`
   post-block.
6. Emits three artifacts in `--output`:
   - `<name>.sql` -- the canonical squash content.
   - `<name>.metadata.json` -- sidecar metadata with topology, fleet versions, overrides, generation timestamp.
   - `<name>.summary.md` -- human-readable summary + per-statement diagnostics.

For SQLite, steps 3 to 5 use temp files instead of a container and read
`sqlite_schema` instead of running `pg_dump`. See
[Squash SQLite migrations](sqlite/squash.html).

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

- The version must be new. It can't be one of the replaced versions.
- List the exact versions in `Replaces`. `ReplacesRange = "1000-1500"` works only if
  the assembly has a migration for every number in the range.

### 5. Test the squash, and keep the originals

Run your migrations on an empty database before you merge the squash. Then keep the
original migrations in the project. The current release stops with
`MigrationLoadException` if a replaced version is missing from the assembly, so don't
use `--remove-originals --confirm-delete` yet.

## Current limits

- **Keep the original migrations.** A squash can't load without them, as described in
  step 5.
- **Only a SQLite squash is known to work on a new database.** The files that the
  current release generates for Postgres, MongoDB, and Couchbase fail there. The
  OpenSearch and Aerospike files have not been shown to work. Databases that already
  have every replaced migration are not affected, because they don't run the file.

## Reviewing a squash PR

Read the **`<name>.summary.md`** artifact, NOT the raw SQL. The summary
narrates:

- Range subsumed and topology captured.
- Per-statement diagnostics (non-determinism scan: any `now()`,
  `gen_random_uuid()`, etc.; classifier surprises).
- Sequence `setval(...)` block emission count.

Spot-check the `metadata.json` `ExpectedFleetVersions` snapshot -- it
records each environment's last-applied version *as seen at generation
time*, which is a useful audit trail of what the fleet looked like when
the squash was created. (It is not consulted at deploy time in v3.0; see
"Squash safety model" below.)

The raw SQL is generated; reviewing it line-by-line is rarely useful.

## Squash safety model: two refusal points

Squash safety in v3.0 is enforced at two points, by two different
mechanisms:

- **Generation time (CLI, `MidRangeFleetException`).** When you run
  `hyperbee-migrations squash`, the fleet readiness check reads every
  environment listed in `--fleet-manifest` and refuses to *create* the
  squash if any registered member is mid-range with respect to the
  proposed `Replaces` range. The fleet manifest is **authoritative**:
  generation safety only covers environments you have listed in it. There
  is **no deploy-time fleet-staleness gate** in v3.0 -- keeping the fleet
  manifest accurate is an operator responsibility (this matches industry
  practice: Django/Flyway/EF Core/Liquibase all rely on operator fleet
  discipline plus recoverability, not a mechanical deploy-time gate).
- **Apply time (runner, `MidRangeSquashException`).** Independently of the
  manifest, the runner refuses loudly at apply time if an environment's
  ledger covers SOME but not ALL of a squash's `Replaces` versions. This
  is the wired safety net: an environment that was missing from the
  manifest at generation time, or fell behind afterwards, still gets a
  loud, recoverable refusal when it reaches the squash -- never a silent
  stranding.

## Recovering from `MidRangeSquashException`

The runner raises this at apply time when an environment's ledger contains
SOME but not ALL of the versions a squash claims to subsume -- typically
because the environment was behind (or unlisted) when the squash was
generated, a backup-restore brought the ledger to an awkward state, or a
migration was manually marked applied. Three documented recovery paths:

1. **Restore from backup** -- preferred when the partial state was caused
   by an accident.
2. **Re-introduce the missing migrations from version control** -- the
   squashed originals remain in git history; restore them, apply them,
   then the squash auto-marks normally on the next runner pass.
3. **`hyperbee-migrations recover from-mid-range`** -- last-resort
   escape hatch. All of the following are required:
   - `--env`, `--squash-version`, `--missing-versions`,
     `--connection`, `--assembly`.
   - The deterministic 12-character acknowledgement token derived from
     `(env-name, squash-version, missing-versions)`. Compute it externally
     and supply it via `--token`; the CLI rejects mismatches.
   - `--ticket-id` and `--reason` (>= 20 chars) for the audit trail.
   - **Only safe** when an external check confirmed the live data state
     matches the squashed schema.

## Provider coverage

All six providers ship squash codegen. Each provider's strategy
canonicalizes the snapshot in its own way (pg_dump for Postgres;
`sqlite_schema` for SQLite; index +
mapping + template + ISM-policy diff for OpenSearch; collection +
secondary-index diff for Couchbase / MongoDB; namespace + set + secondary-
index diff for Aerospike), but the orchestration -- fleet readiness gate,
verification round, ledger-record shape, recovery semantics -- is identical.

| Provider | Snapshot mechanism | Strategy class | Body output |
|---|---|---|---|
| Postgres | `pg_dump --schema-only` against an ephemeral container | `PgDumpSnapshotStrategy` | `.sql` text (`ContentKind.SqlText`) |
| SQLite | `sqlite_schema`, read from a temp-file database | `SchemaSnapshotStrategy` | `.sql` text (`ContentKind.SqlText`) |
| Aerospike | `info("namespaces;sets;sindex")` per namespace | `InfoSnapshotStrategy` | AQL statement form (`ContentKind.SqlText`) |
| OpenSearch | `_index_template` / `_component_template` / `_index/<n>/_mapping` + ISM policy GET | `RestStateDiffStrategy` | JSON-section form (`ContentKind.CanonicalJson`) |
| MongoDB | `listCollections` + per-collection `Indexes.List` admin commands | `IntrospectionSnapshotStrategy` | JSON-section form (`ContentKind.CanonicalJson`) |
| Couchbase | `system:keyspaces` + `system:indexes` (N1QL) + `/pools/default/buckets/<name>` (REST) | `HybridStrategy` | JSON-section form (`ContentKind.CanonicalJson`) |

Shipping codegen for every provider is deliberate: the strategy abstraction
is validated by every provider's implementation, not just one. The
5-interface contract held intact across all six providers without
modification.

### Ephemeral database provisioning

Each provider's snapshot capture round provisions a clean ephemeral
database (a container, or a temp file for SQLite), applies the migration range against it, and reads the
canonical schema state. The provisioning lifecycle goes through
`IEphemeralProvisioner` (in `Hyperbee.Migrations.Squash`):

```csharp
public interface IEphemeralProvisioner
{
    Task<IEphemeralFixture> ProvisionAsync(
        IReadOnlyDictionary<string, string> hints,
        CancellationToken cancellationToken);
}
```

Every per-provider Squash package ships:

- A default provisioner (Testcontainers-backed, except for SQLite) that the
  `{Provider}SquashProvider` default constructor consumes.
- A `(IEphemeralProvisioner)` constructor on
  `{Provider}SquashProvider` so callers can supply an alternate
  provisioner. Useful for integration tests that need to pre-stage a
  container, for embedding the squash codegen in a long-running host,
  or for third-party provisioning shapes (sibling-container, podman,
  remote Docker daemon).

Couchbase additionally ships `CouchbaseSiblingContainerProvisioner`
for the case where the CLI itself runs inside a Docker container.
The sibling-container variant provisions Couchbase on the same Docker
network as the CLI's parent container and returns the fixture with
`network-alias` metadata; the snapshot capture client routes via the
alias instead of through the operator's host network. Operators
running the CLI from a non-containerized workstation use the default
Testcontainers provisioner without thinking about it.

### Re-squash transitivity

The `IMigrationRecordStore.IntersectWithSquashedAsync` per-provider
override enables transitive squash auto-mark: a v3 application can apply
a squash that *itself* replaces an earlier squash, and the runner will
correctly recognize the intermediate squash as satisfied.
**Every provider ships the full transitive override** -- Postgres,
Aerospike, MongoDB, OpenSearch, Couchbase, and SQLite. The
`IMigrationRecordStore` DIM default for this method is fail-loud (it
throws rather than silently returning an empty set), so a future
third-party provider that forgets the override fails visibly instead of
silently dropping re-squash transitivity.

## See also

- [Upgrade guide v2 -> v3](https://github.com/Stillpoint-Software/hyperbee.migrations/blob/main/docs/guides/upgrading-from-v2.md)
- [Resource migrations](resource-migrations.html) -- the script form squash bodies use
- [Multi-provider hosts](multi-provider-hosts.html)
