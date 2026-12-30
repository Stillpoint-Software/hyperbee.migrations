# ADR-0033: A Provider Implements One Squash Interface

**Status:** Accepted
**Date:** 2026-12-30
**Supersedes:** ADR-0025 (NullSquashStrategy as Extension Point)
**Related ADRs:** ADR-0019 (Squash via Replaces Graph), ADR-0024 (Migration Host Discovery), ADR-0032 (Per-Package Versioning)

## Context

The squash command talks to a provider through `ISquashProvider`. Next to it, core had a second set of public types: `ISquashStrategy`, `ISnapshotCanonicalizer`, `ISquashVerifier`, `IDataOpClassifier`, `ISquashGenerationContext`, and `SquashStrategyDescriptor`, which bundled one of each. Six providers implemented them and registered the bundle in `Add{Provider}Migrations`.

Nothing used them as abstractions. The CLI never resolved the bundle, and each provider created its own classes directly. Only tests asked the container for them. Because the types were public, they looked like a contract that every provider must fulfill, and a provider that implemented only `ISquashProvider` looked incomplete.

`NullSquashStrategy` (ADR-0025) was kept for a provider that has no codegen yet. It could not do that job, because the CLI does not look at strategies.

## Decision

**A provider implements `ISquashProvider` and no other squash interface, except `ITopologySignature` for the value it reports.** How it divides the work behind `ISquashProvider` is its own choice.

- Obsolete and hidden in core: `ISquashStrategy`, `ISnapshotCanonicalizer`, `ISquashVerifier`, `IDataOpClassifier`, `ISquashGenerationContext`, `SquashStrategyDescriptor` and `NullSquashStrategy`. Nothing in the repository uses them. They stay until the next major version, because provider packages before 4.2 load them at startup.
- `ITopologySignature` stays. `SquashGenerationResult.Generated` carries one, so it is part of what a provider returns.
- `VerificationResult` and `DataOpClassification` stay, as plain result types that providers can share.
- The strategy, canonicalizer, verifier and classifier classes of the existing providers stay, without the interfaces and without a `ProviderId`. Their methods take the provider's own context type, so a wrong context is a compile error and no longer a `Failed` result.
- `Add{Provider}Migrations` no longer registers squash classes.
- A provider that cannot squash yet returns `SquashGenerationResult.Failed` from `ISquashProvider.GenerateAsync`, or ships no squash package.

Core keeps its public API, so it takes a new minor version, 4.2. The squash classes of the provider packages do change. They are public, but only the provider's own `.Squash` package uses them, so the provider packages also take a minor version: 4.2, and 5.1 for the two Postgres packages.

## Consequences

**Positive:**
- All providers follow one pattern, and the compiler shows what a new provider must implement.
- Applications that only run migrations no longer register squash classes.

**Negative:**
- Code that used a provider's squash classes through these interfaces, or resolved them from the container, must change. Create the class with `new` instead.
- A `.Squash` package from before this change does not work with the new provider package, and NuGet does not prevent the combination. Upgrade the two together.

**Neutral:**
- The squash output, the CLI and the migration ledger do not change.

## Alternatives Considered

- **Require the full set from every provider.** Symmetric too, but it spreads code that nothing uses.
- **Remove the types from core.** Provider packages before 4.2 then fail at startup with `TypeLoadException` when an application upgrades only core, and NuGet does not warn about it. That needs a new major version.
