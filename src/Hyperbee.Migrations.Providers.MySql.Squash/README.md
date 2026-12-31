# Hyperbee.Migrations.Providers.MySql.Squash

Lets the `hyperbee-migrations` CLI collapse a range of old MySQL or MariaDB migrations into one.
Reference this package from a migration project to use `hyperbee-migrations squash --provider mysql`.

It needs Docker: the squash is built and checked in containers. It never changes your
database.

An application that only applies migrations does not need this package;
`Hyperbee.Migrations.Providers.MySql` is enough.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.MySql.Squash
```

The CLI finds the provider through the migration assembly's references. There is nothing to register.
