---
layout: default
title: Exceptions
description: "The exceptions that Hyperbee.Migrations throws, what each one means, and which errors come from the database client."
section: Reference
nav_order: 3
---

# Exceptions

| Exception | Description |
|-----------|-------------|
| `MigrationException` | Base exception for all migration errors |
| `DuplicateMigrationException` | Two migrations share the same version number |
| `MigrationLoadException` | A migration names a method that the runner can't find, or a `ReplacesRange` with no migrations in it |
| `MigrationLockUnavailableException` | Another runner holds the lock. The runner catches it and logs a warning |
| `MigrationTimeoutException` | A resource operation exceeded its timeout |
| `MigrationInterruptedException` | An earlier run stopped partway through a migration |
| `MigrationLedgerIntegrityException` | A ledger row has values that don't fit together |
| `MidRangeSquashException` | The ledger has only some of the versions that a squash replaces |
| `MidRangeFleetException` | The squash tool found an environment that is partway through the range |
| `RetryTimeoutException` | Polling via WaitHelper exceeded its timeout |

All of these except `RetryTimeoutException` derive from `MigrationException`.
Errors from the database client, such as `NpgsqlException`, pass through unchanged,
and so do the exceptions of the OpenSearch provider, which derive from
`OpenSearchProviderException`.

For causes and recovery steps, see [Troubleshooting](troubleshooting.html).
