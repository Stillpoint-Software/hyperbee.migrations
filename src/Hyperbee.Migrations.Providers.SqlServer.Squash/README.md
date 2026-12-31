# Hyperbee.Migrations.Providers.SqlServer.Squash

Lets the `hyperbee-migrations` CLI collapse a range of old SQL Server or Azure SQL migrations into one.
Reference this package from a migration project to use `hyperbee-migrations squash --provider sqlserver`.

It needs Docker: the squash is built and checked in SQL Server containers. It never changes your
database.

An application that only applies migrations does not need this package;
`Hyperbee.Migrations.Providers.SqlServer` is enough.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.SqlServer.Squash
```

The CLI finds the provider through the migration assembly's references. There is nothing to register.
