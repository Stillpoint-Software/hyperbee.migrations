# Hyperbee.Migrations.Providers.Sqlite.Squash

SQLite `ISquashProvider` implementation for the `hyperbee-migrations` CLI. Reference this
package from a migration project to enable `hyperbee-migrations squash --provider sqlite`
against your migration assembly.

It needs no Docker. SQLite runs inside the process, so the scratch databases a squash is
built and verified in are temp files.

An application that only applies migrations does not need this package;
`Hyperbee.Migrations.Providers.Sqlite` is enough.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.Sqlite.Squash
```

The CLI discovers the provider via the migration assembly's reference closure (per
ADR-0024); no manual registration is required.
