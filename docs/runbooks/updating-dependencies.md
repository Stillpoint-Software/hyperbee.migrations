# Updating NuGet dependencies

**Owner:** Hyperbee Migrations maintainers
**Cadence:** before each release, and when reviewing a Dependabot pull request

Versions are in `Directory.Packages.props`. Keep them at the latest release.

1. **AWS SDK.** Update the service packages (`AWSSDK.SecurityToken` and the like) together, to
   releases that ask for the same `AWSSDK.Core`. Do not reference or pin `AWSSDK.Core`; the
   service packages bring it in. Check that every project resolves the same one:

   ```
   dotnet list package --include-transitive
   ```

2. **Older target frameworks.** A package with no newer build for a framework keeps the older
   version there, as a `VersionOverride` in the project file. Dependabot skips most of these (see
   `.github/dependabot.yml`), so update them by hand.
3. **Vulnerabilities.** This must list nothing:

   ```
   dotnet list package --vulnerable --include-transitive
   ```

   If a dependency brings in a vulnerable package and has no newer release, reference the fixed
   version directly, with a comment that says why.
4. Update the table in `docs/site/supported-versions.md`, and add a CHANGELOG entry.
