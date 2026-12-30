---
layout: default
title: Squash Safety and Recovery
description: "What to review in a squash pull request, the two checks that refuse an unsafe squash, and how to recover from each one."
section: Maintaining migrations
nav_order: 2
---

# Squash Safety and Recovery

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
[the safety model](#squash-safety-model-two-refusal-points).)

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
