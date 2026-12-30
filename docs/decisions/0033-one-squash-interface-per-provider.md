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

- Removed from core: `ISquashStrategy`, `ISnapshotCanonicalizer`, `ISquashVerifier`, `IDataOpClassifier`, `ISquashGenerationContext`, `SquashStrategyDescriptor` and `NullSquashStrategy`.
- `ITopologySignature` stays. `SquashGenerationResult.Generated` carries one, so it is part of what a provider returns.
- `VerificationResult` and `DataOpClassification` stay, as plain result types that providers can share.
- The strategy, canonicalizer, verifier and classifier classes of the existing providers stay, without the interfaces and without a `ProviderId`. Their methods take the provider's own context type, so a wrong context is a compile error and no longer a `Failed` result.
- `Add{Provider}Migrations` no longer registers squash classes.
- A provider that cannot squash yet returns `SquashGenerationResult.Failed` from `ISquashProvider.GenerateAsync`, or ships no squash package.

This breaks public API in core and in every provider, so every package takes a new major version in the same change (ADR-0032 Rule 4).

## Consequences

**Positive:**
- All providers follow one pattern, and the compiler shows what a new provider must implement.
- Applications that only run migrations no longer register squash classes.

**Negative:**
- Code that used the removed types, or resolved a squash class from the container, must change. Create the class with `new` instead.
- A 4.x provider does not work with core 5.0. Upgrade the packages together.

**Neutral:**
- The squash output, the CLI and the migration ledger do not change.

## Alternatives Considered

- **Require the full set from every provider.** Symmetric too, but it spreads code that nothing uses.
- **Mark the types obsolete first.** The six providers would keep implementing them, and the two patterns would remain until the next major version.
