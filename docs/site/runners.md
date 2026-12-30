---
layout: default
title: Running Migrations
nav_label: Ways to Run
description: "Run migrations when your application starts, or as a separate deployment step with a standalone runner."
section: Running migrations
nav_order: 1
---

# Running Migrations

You can run migrations inside your application, or as a separate step before you deploy it. Both apply the same migrations
and keep the same ledger, so you can change your mind later.

| | In your application | Standalone runner |
|---|---|---|
| **When it runs** | Every time the application starts | When your pipeline starts it |
| **Good for** | Development, and services that own their database | CI/CD, containers, and applications without schema rights |
| **Database rights** | The application needs the rights to change the schema | Only the runner needs them |
| **If a migration fails** | The application gets the exception | The runner logs it, and most runners still [exit with code 0](standalone-runners.html#exit-codes) |

## In your application

Resolve the runner after you build the host, and call it before the application starts to serve requests:

```csharp
var runner = app.Services.GetRequiredService<PostgresMigrationRunner>();
await runner.RunAsync( cancellationToken );

app.Run();
```

- Use the runner type of [your provider](providers.html#packages). The base `MigrationRunner` works only when the
  application has one provider. See [Multi-Provider Hosts](multi-provider-hosts.html).
- `RunAsync` throws when a migration fails, so the application doesn't start on a schema that is half changed.
- If another instance holds the [lock](locking.html), `RunAsync` returns without running anything.

## As a separate step

The repository has a console application for each provider. It loads your compiled migrations, runs them, and stops. See
[Standalone Runners](standalone-runners.html).

## Choose what to run

Set options when you register the provider:

- **Only some environments:** give a migration a [profile](concepts.html#profiles), and add the profile to `options.Profiles`.
- **Up to a version:** set `options.ToVersion`.
- **Undo:** set `options.Direction = Direction.Down`.

See [Migration Options](migration-options.html) for all of them.
