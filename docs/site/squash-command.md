---
layout: default
title: Squash Command
description: "The hyperbee-migrations command: generate a squash, and recover an environment that has only some of the replaced versions."
section: Maintaining migrations
nav_order: 3
---

# Squash Command

The `hyperbee-migrations` CLI (built from `runners/Hyperbee.Migrations.Cli`)
is a separate operator-facing executable for generating + recovering
squash migrations. It is independent from the per-provider runner
containers above.

> The CLI is not published as a NuGet tool. Build it from the [repository](https://github.com/Stillpoint-Software/hyperbee.migrations):
> `dotnet run -f net11.0 --project runners/Hyperbee.Migrations.Cli -- squash ...`. The examples on this page write that as
> `hyperbee-migrations squash ...`.

```bash
# Generate a squash migration that subsumes versions 1000-2000
hyperbee-migrations squash \
    --provider postgres \
    --connection "Host=...;Database=...;Username=...;Password=..." \
    --range 1000-2000 \
    --output ./squash-out \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --scan-source ./src/MyApp.Migrations \
    --fleet-manifest ./fleet.yaml

# Recover from a mid-range squash state (last-resort escape hatch)
hyperbee-migrations recover from-mid-range \
    --env my-env-name \
    --squash-version 2000 \
    --missing-versions 1500,2000 \
    --connection "Host=...;Database=...;Username=...;Password=..." \
    --assembly ./bin/Release/net10.0/MyApp.Migrations.dll \
    --token <deterministic-token-from-MidRangeSquashException> \
    --ticket-id <3-64-alphanumeric-id> \
    --reason "detailed prose describing why"
```

The squash verb supports every provider. See
[Squashing migrations](squashing-migrations.html) for the full workflow.
