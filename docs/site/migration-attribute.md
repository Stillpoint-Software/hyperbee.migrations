---
layout: default
title: Migration Attribute
description: "Every parameter of the Migration attribute: version, lifecycle methods, journaling, profiles, cron, and the squash properties."
section: Reference
nav_order: 1
---

# Migration Attribute

The `MigrationAttribute` supports several constructor overloads, and the named
properties `Cron`, `Replaces`, and `ReplacesRange`:

```csharp
// Simple -- version only
[Migration(1000)]

// With profiles
[Migration(1000, null, null, true, "development", "staging")]

// With lifecycle methods
[Migration(1000, "StartMethod", "StopMethod")]

// With lifecycle methods and journaling disabled
[Migration(1000, "StartMethod", "StopMethod", false)]

// Full: lifecycle, journaling, and profiles
[Migration(1000, "StartMethod", "StopMethod", true, "production")]

// Cron-scheduled migration (runs when due based on last execution time)
[Migration(1000, Cron = "0 2 * * *")]
```

| Parameter     | Type       | Default | Description                                      |
|---------------|------------|---------|--------------------------------------------------|
| `version`     | `long`     | --      | Unique version number (required)                 |
| `startMethod` | `string`   | `null`  | Method name for start lifecycle (legacy)         |
| `stopMethod`  | `string`   | `null`  | Method name for stop lifecycle (legacy)          |
| `journal`     | `bool`     | `true`  | Whether to record the migration after execution  |
| `profiles`    | `string[]` | `[]`    | Profiles that activate this migration            |
| `Cron`        | `string`   | `null`  | Cron expression for scheduled recurring execution|
| `Replaces`    | `long[]`   | `[]`    | The versions that a squash replaces              |
| `ReplacesRange` | `string` | `null`  | The same as a range, such as `"1000-1500"`       |

See [Continuous Migrations](continuous-migrations.html) for detailed scheduling
and lifecycle documentation.

For `Replaces`, see [Squashing Migrations](squashing-migrations.html).

## Related attributes

| Attribute | Meaning |
|-----------|---------|
| `[StructuralOnly]` | The migration changes only the structure, not data, and is safe to repeat. After an interrupted run, the runner starts it again without asking. |
| `[DataMigration]` | The migration writes data. After an interrupted run, the runner stops until you have checked the data. |

The squash tool reads both. It stops at a migration that writes data and has neither.
