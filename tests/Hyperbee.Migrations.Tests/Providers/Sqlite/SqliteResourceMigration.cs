namespace Hyperbee.Migrations.Tests.Providers.Sqlite;

// Fixture for SqliteResourceRunner: it exists so Migration.VersionedName<T> resolves
// the embedded `widget.sql` resource. The tests construct SqliteResourceRunner
// directly, so UpAsync is never called.
//
// RunnerTests scans this whole assembly for [Migration] types and activates each with
// Activator.CreateInstance, so the fixture carries a profile tag -- which keeps it out
// of every profile-less run -- and a parameterless constructor, the same shape the
// DefaultMigrationConventionsTests fixtures use.
[Migration( 1000, null, null, true, "sqlite-resource-fixture" )]
public class SqliteResourceMigration : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}
