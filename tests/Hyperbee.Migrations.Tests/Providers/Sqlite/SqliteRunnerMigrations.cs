using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Providers.Sqlite.Resources;

// The namespace matches the Resources folder on purpose: ResourceHelper looks a script
// up as {migration namespace}.{version}-{name}.*, which is then exactly the logical
// name MSBuild gives Resources\{version}-{name}\*, so no LogicalName is needed.
namespace Hyperbee.Migrations.Tests.Providers.Sqlite.Resources;

// Fixtures for SqliteRunnerTests. All carry a profile, because RunnerTests scans this
// whole assembly and runs every migration that has none.

// Per-host record of which bodies ran, and hooks into them. Injected, not static:
// the suite runs methods in parallel.
public sealed class MigrationProbe
{
    public const string Profile = "sqlite-runner";

    private readonly List<string> _ran = [];

    public IReadOnlyList<string> Ran
    {
        get { lock ( _ran ) return _ran.ToArray(); }
    }

    public void Record( string entry )
    {
        lock ( _ran ) _ran.Add( entry );
    }

    public Func<CancellationToken, Task> InsideBody { get; set; } = _ => Task.CompletedTask;
}

[Migration( 1000, null, null, true, MigrationProbe.Profile )]
public class CreateWidgets( SqliteResourceRunner<CreateWidgets> runner, MigrationProbe probe ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await runner.AllSqlFromAsync( cancellationToken );
        probe.Record( "up 1000" );
        await probe.InsideBody( cancellationToken );
    }
}

[Migration( 2000, null, null, true, MigrationProbe.Profile )]
public class SeedWidgets( SqliteResourceRunner<SeedWidgets> runner, MigrationProbe probe ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        // second.sql selects the row first.sql inserts, so the order is observable.
        await runner.SqlFromAsync( ["first.sql", "second.sql"], cancellationToken );
        probe.Record( "up 2000" );
    }

    public override async Task DownAsync( CancellationToken cancellationToken = default )
    {
        await runner.SqlFromAsync( "down.sql", TimeSpan.FromSeconds( 30 ), cancellationToken );
        probe.Record( "down 2000" );
    }
}

[Migration( 3000, null, null, true, MigrationProbe.Profile )]
public class BrokenScript( SqliteResourceRunner<BrokenScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.SqlFromAsync( "broken.sql", cancellationToken );
}

[Migration( 3500, null, null, true, MigrationProbe.Profile )]
public class MissingScript( SqliteResourceRunner<MissingScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.SqlFromAsync( "nowhere.sql", cancellationToken );
}

// The documented code-migration shape: inject the factory, open a connection, write.
[Migration( 4000, null, null, true, MigrationProbe.Profile )]
public class InsertFromCode( SqliteConnectionFactory connections, MigrationProbe probe ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );
        await using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO widget (id, name) VALUES (@id, @name)";
        command.Parameters.AddWithValue( "@id", 40 );
        command.Parameters.AddWithValue( "@name", "from code" );
        await command.ExecuteNonQueryAsync( cancellationToken );
        probe.Record( "up 4000" );
    }
}

[Migration( 5000, null, null, true, MigrationProbe.Profile, Replaces = new long[] { 1000, 2000 } )]
public class SquashedWidgets( MigrationProbe probe ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
    {
        probe.Record( "up 5000" );
        return Task.CompletedTask;
    }
}

// Due on the first run, and then not again until next January.
[Migration( 6000, null, null, true, MigrationProbe.Profile, Cron = "0 0 1 1 *" )]
public class YearlyWidgets( MigrationProbe probe ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
    {
        probe.Record( "up 6000" );
        return Task.CompletedTask;
    }
}

// SQLite's create-copy-drop-rename recipe, against a table another table references.
[Migration( 7000, null, null, true, MigrationProbe.Profile )]
public class RebuildParent( SqliteResourceRunner<RebuildParent> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}
