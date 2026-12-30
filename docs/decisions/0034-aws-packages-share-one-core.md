# ADR-0034: AWS Packages Share One Transitive AWSSDK.Core

**Status:** Accepted
**Date:** 2026-12-30
**Related ADRs:** ADR-0032 (Per-Package Versioning)

## Context

Every AWS service package, such as `AWSSDK.SecurityToken`, is built for a certain `AWSSDK.Core` and asks for it as a minimum. Core holds the request pipeline, signing and credentials, so all AWS packages in an application run on the one Core that NuGet picks.

A Core that a package was not built for fails at runtime, not at build. This happened here: `OpenSearch.Net.Auth.AwsSigV4`, built for SDK v3, ran on Core 4.1, and every signed OpenSearch request failed.

We referenced `AWSSDK.Core` directly, with its own version in `Directory.Packages.props`. Dependabot then moved it on its own, ahead of the service packages. The projects also disagreed: `OpenSearch.Aws` used 4.1.100.3, while a project that references only `AWSSDK.DynamoDBv2` got 4.1.100.2.

## Decision

**Rule 1: `AWSSDK.Core` is always a transitive dependency.** No project references it, and `Directory.Packages.props` has no version for it. The service packages bring in the Core they were built for.

**Rule 2: all AWS service packages ask for the same `AWSSDK.Core`.** Update them together, to releases whose minimum Core is the same. If the newest releases do not agree, stay on the newest set that does.

To check, every project must list the same `AWSSDK.Core`:

```
dotnet list package --include-transitive
```

`OpenSearch.Net.Auth.AwsSigV4` is not an AWS package and is released less often. It asks for an older Core of the same minor line, 4.1.1.2. The Core from the service packages must be at least that.

## Consequences

**Positive:**
- Every project, and every application that uses several of our packages, runs on a Core that its AWS packages were built for.
- Dependabot no longer raises Core on its own.

**Negative:**
- A fix that is only in a newer Core reaches us with the next service package release. An application that needs it earlier can reference that Core itself.
- `OpenSearch.Aws` has `AWSCredentials`, a Core type, in its public API but gets Core only through `AWSSDK.SecurityToken`. That reference must stay. It is needed at runtime in any case, for web identity and assume-role credentials.

## Alternatives Considered

- **Pin Core centrally at the latest release.** This is what we had. It makes Core newer than what the service packages were built for, and it does not reach projects that have no direct reference.
- **Pin Core for every project, with central transitive pinning.** All projects would agree, but someone must then keep the pin in step with the service packages by hand, which is what they already do for us.
