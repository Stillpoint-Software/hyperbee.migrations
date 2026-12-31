# Hyperbee.Migrations.Providers.Cassandra.Squash

Lets the `hyperbee-migrations` CLI collapse a range of old Cassandra or ScyllaDB migrations into one.
Reference this package from a migration project to use `hyperbee-migrations squash --provider cassandra`.

It needs Docker: the squash is built and checked in single-node containers. It never changes your
cluster.

An application that only applies migrations does not need this package;
`Hyperbee.Migrations.Providers.Cassandra` is enough.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.Cassandra.Squash
```

The CLI finds the provider through the migration assembly's references. There is nothing to register.
