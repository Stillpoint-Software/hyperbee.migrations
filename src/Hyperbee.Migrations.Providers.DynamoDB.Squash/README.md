# Hyperbee.Migrations.Providers.DynamoDB.Squash

Lets the `hyperbee-migrations` CLI collapse a range of old DynamoDB migrations into one.
Reference this package from a migration project to use `hyperbee-migrations squash --provider dynamodb`.

It needs Docker: the squash is built and checked in DynamoDB Local containers. It never
reads or changes the tables in your AWS account.

An application that only applies migrations does not need this package;
`Hyperbee.Migrations.Providers.DynamoDB` is enough.

## Install

```bash
dotnet add package Hyperbee.Migrations.Providers.DynamoDB.Squash
```

The CLI finds the provider through the migration assembly's references. There is nothing to register.
