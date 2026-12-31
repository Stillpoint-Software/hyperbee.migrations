---
layout: default
title: Overview
description: "What Hyperbee.Migrations does and what makes it strong: NoSQL support, resource migrations, squash, and continuous migrations."
section: Start here
nav_order: 1
---

# Overview

Hyperbee.Migrations changes a database in numbered steps that you keep in source control. Each step is a C# class. The
library runs every step once in each environment, in order, and records what it ran in that database.

## What makes it strong

- **NoSQL databases are first-class.** [Aerospike, Couchbase, DynamoDB, MongoDB, and OpenSearch](providers.html) each have a script
  language for what that database needs, such as secondary indexes, scopes, index templates, and alias swaps.
  MySQL, PostgreSQL, SQL Server, and SQLite run plain SQL, and Cassandra runs plain CQL.
- **Changes can be files.** A [resource migration](resource-migrations.html) runs embedded scripts and loads documents from
  JSON. The files are easy to review, and they ship inside your assembly.
- **A long history can become one migration.** The [squash tool](squashing-migrations.html) runs your migrations on a
  temporary database and writes the result as one. Environments that already ran the originals record it without running it.
- **Migrations can repeat.** A [continuous migration](continuous-migrations.html) runs on a cron schedule, or keeps going
  until its work is done, with the same ledger and lock.

## How a run works

1. **Lock.** The runner takes a lock in the database, so that two instances don't run at the same time.
2. **Find.** It finds the classes with a `[Migration]` attribute in your assemblies, and sorts them by version.
3. **Compare.** It reads the ledger, which lists the migrations that this database already has.
4. **Apply.** It runs each missing migration, and adds a record to the ledger after each one.

The next run finds the records and does nothing.

## What you choose

| Choice | Options |
|--------|---------|
| How to write a change | [C# code](code-migrations.html), or [script and JSON files](resource-migrations.html) that are embedded in the assembly. One project can use both. |
| When to run | [When the application starts, or as a separate step](runners.html) before you deploy. |
| Where a change applies | Everywhere, or only in environments with a [profile](concepts.html#profiles) such as `development`. |
| How often | Once, or [on a schedule](continuous-migrations.html). |

## Where to go next

- **New here:** follow [Getting Started](getting-started.html), then read [Concepts](concepts.html).
- **Know your database:** go to its page under [Providers](providers.html) for a complete program.
- **Long history:** [squash old migrations](squashing-migrations.html) into one.
- **Something failed:** look it up in [Troubleshooting](troubleshooting.html).
