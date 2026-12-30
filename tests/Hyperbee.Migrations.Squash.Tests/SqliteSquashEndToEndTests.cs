using System.Reflection;
using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Providers.Sqlite.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

// The real provider, runner and engine against real files. SQLite needs no container, so
// what the other providers cover in LocalOnly integration tests runs on every build here.

[TestClass]
public class SqliteSquashEndToEndTests
{
    // Other tests in this project discover every unscoped migration in the assembly.
    private const string Profile = "sqlite-squash-e2e";

    private string _directory = null!;
    private string _live = null!;

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine( Path.GetTempPath(), "hb-sqlite-squash-" + Guid.NewGuid().ToString( "N" ) );
        Directory.CreateDirectory( _directory );
        _live = Database( "live" );
        Execute( _live, "PRAGMA user_version = 0" );
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete( _directory, recursive: true );

    // ---- what a squash contains --------------------------------------------

    [TestMethod]
    public async Task Squash_FromTheFirstMigration_BuildsTheSameDatabase()
    {
        var generated = await GenerateAsync( [typeof( Schema ), typeof( Features )], 1, 2 );

        generated.Kind.Should().Be( ContentKind.SqlText );
        generated.Replaces.Should().Equal( 1L, 2L );
        generated.Topology.ProviderId.Should().Be( "sqlite" );

        // applied by hand to an empty file, with no part of the provider involved
        var fresh = Database( "fresh" );
        Execute( fresh, generated.Content );

        Query( fresh, "SELECT type || ' ' || name FROM sqlite_schema WHERE sql IS NOT NULL AND name NOT LIKE 'notes_%' AND name NOT LIKE 'sqlite_%' ORDER BY 1" )
            .Should().Equal( "index ix_users_email", "table audit", "table notes", "table users", "trigger users_ai", "view emails" );

        // the counter carries on where the migrations left it, and the trigger works
        Execute( fresh, "INSERT INTO users (email) VALUES ('new@example.com')" );
        Query( fresh, "SELECT id FROM users" ).Should().Equal( "8" );
        Query( fresh, "SELECT count(*) FROM audit" ).Should().Equal( "1" );
        Execute( fresh, "INSERT INTO notes (body) VALUES ('hello world')" );
        Query( fresh, "SELECT body FROM notes WHERE notes MATCH 'world'" ).Should().Equal( "hello world" );
        Query( fresh, "PRAGMA user_version" ).Should().Equal( "42" );
        Query( fresh, "PRAGMA application_id" ).Should().Equal( "7" );
    }

    [TestMethod]
    public async Task Squash_LeavesOutTheLedger()
    {
        var generated = await GenerateAsync( [typeof( Schema )], 1, 1 );

        generated.Content.Should().NotContain( "migration_ledger" );
    }

    [TestMethod]
    public async Task Squash_LeavesOutALedgerWithACustomName()
    {
        var host = new Host( [typeof( Schema )], opts =>
        {
            opts.TableName = "applied";
            opts.LockName = "applied_lock";
            opts.ReplacesName = "applied_replaces";
        } );

        var generated = (await GenerateAsync( host, 1, 1 )).Should().BeOfType<SquashGenerationResult.Generated>().Subject;

        generated.Content.Should().NotContain( "applied" );
    }

    [TestMethod]
    public async Task Squash_IsDeterministic()
    {
        var first = await GenerateAsync( [typeof( Schema ), typeof( Features )], 1, 2 );
        var second = await GenerateAsync( [typeof( Schema ), typeof( Features )], 1, 2 );

        second.Content.Should().Be( first.Content );
    }

    [TestMethod]
    public async Task Squash_ReportsRowsAndClockReads()
    {
        var generated = await GenerateAsync( [typeof( Schema ), typeof( Features )], 1, 2 );

        generated.Diagnostics.Should().Contain( d => d.StartsWith( "[Data] users:" ) && d.Contains( "1 row(s)" ) );
        generated.Diagnostics.Should().Contain( d => d.Contains( "audit" ) && d.Contains( "current_timestamp" ) );
        generated.Diagnostics.Should().HaveCount( 2 );
    }

    // A range end that no migration has must not let the runner carry on past it.
    [TestMethod]
    public async Task Squash_RangeEndBetweenVersions_StopsAtTheLastMigrationInRange()
    {
        var generated = await GenerateAsync( [typeof( Schema ), typeof( Features ), typeof( Later )], 1, 3 );

        generated.Replaces.Should().Equal( 1L, 2L );
        generated.Content.Should().NotContain( "later" );
    }

    // ---- a range that starts after other migrations -------------------------

    [TestMethod]
    public async Task Squash_LaterRange_EmitsOnlyTheDifference()
    {
        var generated = await GenerateAsync( [typeof( Schema ), typeof( Features ), typeof( Later )], 5, 5 );

        generated.Replaces.Should().Equal( 5L );
        generated.Content.Should().Be(
            "DROP TRIGGER \"users_ai\";\n\n" +
            "DROP VIEW \"emails\";\n\n" +
            "DROP TABLE \"audit\";\n\n" +
            "CREATE TABLE later (id INTEGER PRIMARY KEY AUTOINCREMENT);\n\n" +
            "CREATE VIEW emails AS SELECT id, email FROM users;\n\n" +
            "PRAGMA user_version = 43;\n\n" +
            "DELETE FROM sqlite_sequence WHERE name = 'users';\n\n" +
            "INSERT INTO sqlite_sequence (name, seq) VALUES ('users', 9);\n" );
    }

    // Dropping a view takes its INSTEAD OF triggers with it, including ones the range left alone.
    [TestMethod]
    public async Task Squash_RangeThatChangesAView_RestoresTheTriggersOnIt()
    {
        var generated = await GenerateAsync( [typeof( Schema ), typeof( ViewWithTrigger ), typeof( ChangesTheView )], 10, 10 );

        generated.Content.Should().Be(
            "DROP VIEW \"names\";\n\n" +
            "CREATE VIEW names AS SELECT id, email FROM users;\n\n" +
            "CREATE TRIGGER names_del INSTEAD OF DELETE ON names BEGIN DELETE FROM users WHERE email = OLD.email; END;\n" );
    }

    [TestMethod]
    public async Task Squash_RangeThatAltersAnEarlierTable_IsRefused()
    {
        var result = await GenerateAsync( new Host( [typeof( Schema ), typeof( AltersUsers )] ), 6, 6 );

        var failed = result.Should().BeOfType<SquashGenerationResult.Failed>().Subject;
        failed.Detail.Should().Contain( "users" ).And.Contain( "Start the range" );
    }

    [TestMethod]
    public async Task Squash_RangeThatIncludesTheAlteredTable_IsAccepted()
    {
        var generated = await GenerateAsync( [typeof( Schema ), typeof( AltersUsers )], 1, 6 );

        generated.Content.Should().Contain( "nickname" );
    }

    [TestMethod]
    public async Task Squash_RangeWithNoSchemaChange_SaysSo()
    {
        var generated = await GenerateAsync( [typeof( Schema ), typeof( DataOnly )], 7, 7 );

        generated.Content.Should().StartWith( "--" );
        generated.Diagnostics.Should().Contain( d => d.StartsWith( "[Empty]" ) );
    }

    // ---- the whole operator workflow ----------------------------------------

    [TestMethod]
    public async Task GeneratedSquash_RunsOnAFreshInstall_AndIsMarkedOnAMatureOne()
    {
        var originals = new[] { typeof( Schema ), typeof( Features ) };
        SquashOfOneAndTwo.Script = (await GenerateAsync( originals, 1, 2 )).Content;

        // fresh: the originals are gone, so only the squash can have built the schema
        var fresh = Database( "fresh" );
        await RunAsync( new Host( [typeof( SquashOfOneAndTwo )] ), fresh );

        // mature: the originals already ran, so the squash is recorded and not run, whether
        // the assembly still has them or not
        SquashOfOneAndTwo.Runs = 0;
        var kept = Database( "kept" );
        await RunAsync( new Host( originals ), kept );
        await RunAsync( new Host( [.. originals, typeof( SquashOfOneAndTwo )] ), kept );
        Query( kept, "SELECT count(*) FROM migration_ledger" ).Should().Equal( "3" );

        var mature = Database( "mature" );
        await RunAsync( new Host( originals ), mature );
        await RunAsync( new Host( [typeof( SquashOfOneAndTwo )] ), mature );

        SquashOfOneAndTwo.Runs.Should().Be( 0 );
        Query( mature, "SELECT count(*) FROM migration_ledger" ).Should().Equal( "3" );

        const string schema = "SELECT sql FROM sqlite_schema WHERE sql IS NOT NULL AND tbl_name NOT LIKE 'migration_%' ORDER BY name";
        Normalize( Query( fresh, schema ) ).Should().Equal( Normalize( Query( mature, schema ) ) );

        static IEnumerable<string> Normalize( IEnumerable<string> sql ) => sql.Select( s => s.Replace( "\r\n", "\n" ) );
    }

    [TestMethod]
    public async Task Squash_WithTheOriginalsDeleted_IsRefusedWhenOnlySomeWereApplied()
    {
        await RunAsync( new Host( [typeof( Schema )] ), _live );

        var act = () => RunAsync( new Host( [typeof( SquashOfOneAndTwo )] ), _live );

        (await act.Should().ThrowAsync<MidRangeSquashException>()).Which.MissingVersions.Should().Equal( 2L );
    }

    // ---- safety -------------------------------------------------------------

    [TestMethod]
    public async Task Squash_MissingLiveDatabase_FailsAndCreatesNothing()
    {
        var typo = Path.Combine( _directory, "typo.db" );

        var result = await GenerateAsync( new Host( [typeof( Schema )] ), 1, 1, $"Data Source={typo}" );

        result.Should().BeOfType<SquashGenerationResult.Failed>();
        File.Exists( typo ).Should().BeFalse();
    }

    [TestMethod]
    public async Task Squash_NeverWritesToTheLiveDatabase()
    {
        await GenerateAsync( [typeof( Schema )], 1, 1 );

        Query( _live, "SELECT count(*) FROM sqlite_schema" ).Should().Equal( "0" );
    }

    [TestMethod]
    public async Task Squash_HostThatIgnoresTheScratchDatabase_IsRefusedBeforeItRuns()
    {
        var host = new Host( [typeof( Schema )] ) { AlwaysConnectTo = _live };

        var result = await GenerateAsync( host, 1, 1 );

        result.Should().BeOfType<SquashGenerationResult.Failed>().Which.Detail.Should().Contain( "scratch database" );
        Query( _live, "SELECT count(*) FROM sqlite_schema" ).Should().Equal( "0" );
    }

    // A migration that builds something different each time cannot be squashed, and the
    // verification round is what notices.
    [TestMethod]
    public async Task Squash_UnrepeatableMigration_FailsVerification_UnlessSkipped()
    {
        var host = new Host( [typeof( Unrepeatable )] );

        (await GenerateAsync( host, 8, 8 ))
            .Should().BeOfType<SquashGenerationResult.Failed>().Which.Detail.Should().Contain( "verification failed" );

        (await GenerateAsync( host, 8, 8, options: new SquashGenerationOptions { SkipVerifyForTestingOnly = true } ))
            .Should().BeOfType<SquashGenerationResult.Generated>();
    }

    [TestMethod]
    public async Task ScratchDatabase_IsDeleted()
    {
        var fixture = await new SqliteEphemeralProvisioner().ProvisionAsync( new Dictionary<string, string>(), default );
        Execute( fixture.ConnectionString, "PRAGMA journal_mode = WAL; CREATE TABLE t (id)" );
        var path = fixture.Metadata["path"];
        File.Exists( path ).Should().BeTrue();

        await fixture.DisposeAsync();

        Directory.Exists( Path.GetDirectoryName( path ) ).Should().BeFalse();
    }

    // ---- probing ------------------------------------------------------------

    [TestMethod]
    public async Task Probe_ReturnsTheHighestAppliedVersion()
    {
        var provider = new SqliteSquashProvider();
        (await provider.ProbeLastAppliedVersionAsync( _live, null, default )).Should().Be( 0 );

        await RunAsync( new Host( [typeof( Schema ), typeof( Features )] ), _live );
        (await provider.ProbeLastAppliedVersionAsync( _live, null, default )).Should().Be( 2 );
    }

    // An in-flight sentinel names a migration that started, not one that finished.
    [TestMethod]
    public async Task Probe_IgnoresRowsThatAreNotAppliedMigrations()
    {
        await RunAsync( new Host( [typeof( Schema )] ), _live );
        Execute( _live, $"INSERT INTO migration_ledger (record_id, run_on) VALUES ('{InProgressRecord.IdFor( "record.9.pending" )}', '2026-01-01T00:00:00Z')" );

        (await new SqliteSquashProvider().ProbeLastAppliedVersionAsync( _live, null, default )).Should().Be( 1 );
    }

    [TestMethod]
    public async Task Probe_UsesTheConfiguredTableName()
    {
        await RunAsync( new Host( [typeof( Schema )], opts => opts.TableName = "applied" ), _live );
        var provider = new SqliteSquashProvider();

        (await provider.ProbeLastAppliedVersionAsync( _live, new Dictionary<string, string> { ["table-name"] = "applied" }, default )).Should().Be( 1 );
        (await provider.ProbeLastAppliedVersionAsync( _live, new Dictionary<string, string>(), default )).Should().Be( 0 );
    }

    [TestMethod]
    public async Task Probe_MissingDatabase_ThrowsRatherThanReportingNothingApplied()
    {
        var typo = Path.Combine( _directory, "typo.db" );
        var act = () => new SqliteSquashProvider().ProbeLastAppliedVersionAsync( $"Data Source={typo}", null, default );

        await act.Should().ThrowAsync<SqliteException>();
        File.Exists( typo ).Should().BeFalse();
    }

    // ---- helpers ------------------------------------------------------------

    private string Database( string name ) => $"Data Source={Path.Combine( _directory, name + ".db" )};Pooling=False";

    private async Task<SquashGenerationResult.Generated> GenerateAsync( Type[] migrations, long from, long to )
    {
        var result = await GenerateAsync( new Host( migrations ), from, to );

        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"{failed.Detail}\n{failed.Cause}" );

        return (SquashGenerationResult.Generated) result;
    }

    private Task<SquashGenerationResult> GenerateAsync(
        Host host, long from, long to, string live = null, SquashGenerationOptions options = null )
    {
        var descriptors = host.Migrations
            .Select( t => new MigrationDescriptor( t, t.GetCustomAttribute<MigrationAttribute>(), [] ) )
            .Where( d => d.Attribute.Version >= from && d.Attribute.Version <= to )
            .OrderBy( d => d.Attribute.Version )
            .ToArray();

        return new SqliteSquashProvider().GenerateAsync( new SquashRequest
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = live ?? _live,
            Descriptors = descriptors,
            MigrationHost = host,
            Options = options ?? new SquashGenerationOptions { LowerBound = from, UpperBound = to },
            ProviderOptions = new Dictionary<string, string>()
        }, CancellationToken.None );
    }

    private static async Task RunAsync( Host host, string connectionString )
    {
        await using var services = (ServiceProvider) await host.ConfigureAsync( new MigrationHostContext( connectionString ) );
        await services.GetRequiredService<SqliteMigrationRunner>().RunAsync();
    }

    private static void Execute( string connectionString, string sql )
    {
        using var connection = new SqliteConnection( connectionString );
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<string> Query( string connectionString, string sql )
    {
        using var connection = new SqliteConnection( connectionString );
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();

        var rows = new List<string>();
        while ( reader.Read() )
            rows.Add( reader.GetString( 0 ) );
        return rows;
    }

    // Limits discovery to the migrations a test names.
    private sealed class MigrationSet( Type[] types ) : Assembly
    {
        public override Type[] GetTypes() => types;
    }

    private sealed class Host( Type[] migrations, Action<SqliteMigrationOptions> configure = null ) : IMigrationHost
    {
        public Type[] Migrations => migrations;
        public string AlwaysConnectTo { get; init; }

        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default )
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddSqliteConnection( AlwaysConnectTo ?? context.ConnectionString );
            services.AddSqliteMigrations( opts =>
            {
                opts.Assemblies = [new MigrationSet( migrations )];
                opts.Profiles.Add( Profile );
                configure?.Invoke( opts );
                context.OverrideOptions?.Invoke( opts );
            } );

            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }

    // ---- migrations ----------------------------------------------------------

    public abstract class Script( SqliteConnectionFactory connections, string sql ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            await using var connection = await connections.OpenConnectionAsync( cancellationToken );
            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            await command.ExecuteNonQueryAsync( cancellationToken );
        }
    }

    [Migration( 1, null, null, true, Profile )]
    public class Schema( SqliteConnectionFactory c ) : Script( c, """
        CREATE TABLE users (id INTEGER PRIMARY KEY AUTOINCREMENT, email TEXT NOT NULL);
        CREATE UNIQUE INDEX ix_users_email ON users (email);
        """ );

    [Migration( 2, null, null, true, Profile )]
    public class Features( SqliteConnectionFactory c ) : Script( c, """
        CREATE TABLE audit (user_id INTEGER, at TEXT DEFAULT CURRENT_TIMESTAMP);
        CREATE VIEW emails AS SELECT email FROM users;
        CREATE VIRTUAL TABLE notes USING fts5(body);
        INSERT INTO users (id, email) VALUES (7, 'seed@example.com');
        CREATE TRIGGER users_ai AFTER INSERT ON users BEGIN
            SELECT CASE WHEN NEW.email = '' THEN RAISE(ABORT, 'email; required') END;
            INSERT INTO audit (user_id) VALUES (NEW.id);
        END;
        PRAGMA user_version = 42;
        PRAGMA application_id = 7;
        """ );

    [Migration( 5, null, null, true, Profile )]
    public class Later( SqliteConnectionFactory c ) : Script( c, """
        DROP TRIGGER users_ai;
        DROP TABLE audit;
        DROP VIEW emails;
        CREATE VIEW emails AS SELECT id, email FROM users;
        CREATE TABLE later (id INTEGER PRIMARY KEY AUTOINCREMENT);
        INSERT INTO users (id, email) VALUES (9, 'later@example.com');
        PRAGMA user_version = 43;
        """ );

    [Migration( 6, null, null, true, Profile )]
    public class AltersUsers( SqliteConnectionFactory c ) : Script( c, "ALTER TABLE users ADD COLUMN nickname TEXT;" );

    [Migration( 7, null, null, true, Profile )]
    public class DataOnly( SqliteConnectionFactory c ) : Script( c, "UPDATE users SET email = lower(email);" );

    [Migration( 8, null, null, true, Profile )]
    public class Unrepeatable( SqliteConnectionFactory c ) : Script( c, $"CREATE TABLE t_{Guid.NewGuid():N} (id);" );

    [Migration( 9, null, null, true, Profile )]
    public class ViewWithTrigger( SqliteConnectionFactory c ) : Script( c, """
        CREATE VIEW names AS SELECT email FROM users;
        CREATE TRIGGER names_del INSTEAD OF DELETE ON names BEGIN DELETE FROM users WHERE email = OLD.email; END;
        """ );

    [Migration( 10, null, null, true, Profile )]
    public class ChangesTheView( SqliteConnectionFactory c ) : Script( c, """
        DROP VIEW names;
        CREATE VIEW names AS SELECT id, email FROM users;
        CREATE TRIGGER names_del INSTEAD OF DELETE ON names BEGIN DELETE FROM users WHERE email = OLD.email; END;
        """ );

    [Migration( 3, null, null, true, Profile, Replaces = [1, 2] )]
    public class SquashOfOneAndTwo( SqliteConnectionFactory c ) : Script( c, Script )
    {
        public static new string Script { get; set; }
        public static int Runs { get; set; }

        public override Task UpAsync( CancellationToken cancellationToken = default )
        {
            Runs++;
            return base.UpAsync( cancellationToken );
        }
    }
}
