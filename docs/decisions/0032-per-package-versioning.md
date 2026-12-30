# ADR-0032: Each Package Is Versioned and Released Independently

**Status:** Accepted
**Date:** 2026-12-17
**Related ADRs:** ADR-0031 (Test Tiers and What Gates CI)

## Context

Through 4.0.0 every package shipped at one version. A single root `version.json` held it, `create_release.yml` set it through the shared `set_version.yml`, and the shared pack step stamped it onto every package with `-p:PackageVersion`. The CHANGELOG called this the lockstep versioning policy; no ADR recorded it.

Most changes touch one provider. 4.0.0 changed only OpenSearch, yet all twelve packages took the new major. A Postgres fix forced a release of the MongoDB, Aerospike, Couchbase and OpenSearch packages with no change in them. Consumers saw version bumps that carried nothing, and a major bump in one provider claimed a breaking change in all the others.

## Decision

**Rule 1: every package under `src/` has its own `version.json`.** It inherits the root file, sets the package's `major.minor`, sets `versionHeightOffset` to -1, and filters on its own folder and the shared build inputs: `Directory.Build.props`, `Directory.Packages.props` and `build/`, which holds source compiled into every project:

```json
{
  "inherit": true,
  "version": "4.1",
  "versionHeightOffset": -1,
  "pathFilters": [ ".", ":/Directory.Build.props", ":/Directory.Packages.props", ":/build" ]
}
```

Nerdbank.GitVersioning then computes the patch number from the commits that touched those paths since `version` last changed. The offset makes the commit that sets a version produce `x.y.0`. A commit elsewhere in the repository does not move the package's version.

**Rule 2: a release publishes only packages whose version is not on nuget.org yet.** The pack step no longer forces one version onto every package (`per_project_versions` on the shared pack-and-publish action). An unchanged package re-packs to the version already published and is not pushed. `create_release.yml` lists the new versions on a draft release, and `manage_package.yml` tags each package it pushes as `<PackageId>/v<Version>`.

**Rule 3: a minor or major bump is a pull request that edits that package's `version.json`.** No workflow sets versions.

**Rule 4: a package's major version never trails the major of a package it references.** When core takes a breaking change and goes to 5.0, every package that references core goes to 5.0 in the same pull request. `.github/scripts/check_package_versions.py` enforces this and Rule 1 on every pull request.

Rule 4 exists because of how the dependency floor is written. A provider's package declares the version of core it was built against as a minimum, for example `Hyperbee.Migrations >= 4.1.3`. NuGet satisfies that minimum with 5.0. If 5.0 is binary-incompatible, the 4.x provider then fails at runtime.

**Exception, 2026-12-30: core 4.2 breaks public API without a new major version.** ADR-0033 removed squash types that nothing outside the providers used. Rule 4 would have moved every package to 5.0, and the Postgres packages to 6.0, for a change that most applications never see. Every package takes a new minor version in the same change instead: 4.2, and 5.1 for the two Postgres packages. Packages published before it do not work with core 4.2, and their dependency floor does not say so, so the CHANGELOG tells users to upgrade all packages together. The exception covers this release only. Rule 4 still applies to the next breaking change.

## Consequences

**Positive:**
- A change to one provider publishes that provider only. A core change publishes core only; providers keep working against the newer core through their dependency floor.
- Dependency floors are exact and need no upkeep. The floor is the dependency's version at the commit the package was built from.
- A package can never be published against unreleased changes in a package it references. Both are packed from the same commit, and the changed dependency gets a new version, so it is pushed in the same release.

**Negative:**
- Maintainers no longer choose patch numbers. A package's patch number counts commits to its folder, so it can jump, for example from 4.1.2 to 4.1.7.
- A change to `Directory.Build.props`, `Directory.Packages.props` or `build/` gives every package a new version, even when a dependency bump affects one provider. This is conservative rather than wrong: each package's dependency set did change.
- Every package packs the root `LICENSE` and `assets/icon.png`, which are outside the path filters. A change to them alone ships with each package's next release, not on its own. Each package's `README.md` lives in its own folder, so a README change does give that package a new version.
- Packages of one product line carry different versions. Consumers mixing providers rely on the dependency floors, not on matching numbers.

**Neutral:**
- The root `version.json` still applies to the runners, samples and tests, and still supplies `publicReleaseRefSpec` to every package through `inherit`.
- 4.1.0 is the first release under this ADR. Every `version.json` starts at `4.1` with the offset, so each package computes 4.1.0 until it changes, and that first release publishes all 12 packages at 4.1.0. After it, a release publishes only the packages that changed.
- The first package-scoped major is Npgsql 11 in `Hyperbee.Migrations.Providers.Postgres` and `.Postgres.Squash`: those two go to 5.0 while every other package stays on 4.1.

## Alternatives Considered

- **Keep one version, publish only changed packages.** Smallest tooling change, but semantic versioning stops meaning anything: a breaking change in Postgres would move the shared counter to 5.0, and MongoDB's next release would claim a major version with no breaking change in it.
- **Hand-set version per package, release by choosing packages.** Keeps patch numbers tidy. It also lets a provider ship against core changes that are not released yet, because nothing ties the two together, and that fails at runtime. A guard could close the gap, at the cost of more machinery than Rule 1 needs.
- **Add core's folder to every provider's path filters.** Every core change would then republish every provider, which is the problem this ADR removes. Rule 4 covers the one case where it matters, a core major bump.

## References

- Nerdbank.GitVersioning: [path filters](https://github.com/dotnet/Nerdbank.GitVersioning/blob/main/docfx/docs/path-filters.md), [version.json](https://github.com/dotnet/Nerdbank.GitVersioning/blob/main/docfx/docs/versionJson.md)
- Shared action: `Stillpoint-Software/shared-workflows/.github/actions/pack-and-publish`, input `per_project_versions`
