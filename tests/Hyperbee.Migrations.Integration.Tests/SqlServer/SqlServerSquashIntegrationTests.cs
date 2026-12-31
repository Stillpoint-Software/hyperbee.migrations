using Hyperbee.Migrations.Integration.Tests.Container.SqlServer;
using Hyperbee.Migrations.Integration.Tests.SqlServer.Resources;
using Hyperbee.Migrations.Providers.SqlServer;
using Hyperbee.Migrations.Providers.SqlServer.Resources;
using Hyperbee.Migrations.Providers.SqlServer.Squash;
using Hyperbee.Migrations.SqlServer.Samples;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests.SqlServer;

#if INTEGRATIONS

[TestClass]
// Gating (ADR-0031): the shared container, no image build.
[TestCategory( "Gating" )]
public class SqlServerSquashIntegrationTests
{
    private static readonly Type[] Store = [typeof( CreateStore ), typeof( ChangeStore )];

    [TestMethod]
    public async Task A_squash_of_the_sample_runs_on_an_empty_database()
    {
        var live = await SqlServerTestDatabase.CreateAsync();
        var host = new SqlServerMigrationsHost();

        // The real provisioner, as the CLI uses it.
        var result = await new SqlServerSquashProvider().GenerateAsync(
            Request( live, host, 1000, 3000, typeof( SqlServerMigrationsHost ).Assembly.GetTypes(),
                new() { ["image"] = "mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04" } ), default );

        var generated = Generated( result );
        Assert.Contains( "[Data]", string.Join( "\n", generated.Diagnostics ) );

        var target = await SqlServerTestDatabase.CreateAsync();
        await ApplyAsync( target, generated.Content );

        Assert.AreEqual( 0, await target.ScalarAsync<int>( "SELECT COUNT(*) FROM sample.users" ) );
    }

    [TestMethod]
    public async Task A_squash_from_the_start_creates_the_final_schema()
    {
        var script = Generated( await GenerateAsync( 1000, 2000, Store ) ).Content;

        Assert.Contains( "CREATE PROCEDURE store.recent", script );
        Assert.Contains( "DECIMAL (18, 4)", script );
        Assert.Contains( "GRANT SELECT", script );
        Assert.Contains( "COLLATE SQL_Latin1_General_CP1_CI_AS", script );
        Assert.DoesNotContain( "COLLATE Latin1_General_CS_AS", script );
        Assert.DoesNotContain( "[old]", script );
        Assert.DoesNotContain( "[migration]", script );
        Assert.DoesNotContain( "$(DatabaseName)", script );
        Assert.Contains( "$(literal)", script );

        Assert.AreEqual( script, Generated( await GenerateAsync( 1000, 2000, Store ) ).Content );
    }

    [TestMethod]
    public async Task A_later_range_finds_the_constraints_that_the_server_named()
    {
        var generated = Generated( await GenerateAsync( 2000, 2000, Store ) );
        var script = generated.Content;

        Assert.Contains( "[Data] store.orders: rows from before the range lose old", string.Join( "\n", generated.Diagnostics ) );

        Assert.AreEqual( 5, script.Split( "DECLARE @drop" ).Length - 1 );

        // Here the server gives the constraints other names than in the scratch database.
        var target = await SqlServerTestDatabase.CreateAsync();
        await target.ExecuteAsync( "CREATE TABLE dbo.other (id int PRIMARY KEY DEFAULT 1 CHECK (id > 0))" );
        await using ( var provider = target.Host( migrations: typeof( CreateStore ) ) )
            await provider.GetRequiredService<SqlServerMigrationRunner>().RunAsync();

        await target.ExecuteAsync( "INSERT store.orders (id, code) VALUES (1, 1)" );
        await target.ExecuteAsync( "INSERT store.tally (id, note) VALUES (7, N'kept')" );
        await ApplyAsync( target, script );

        Assert.AreEqual( 2, await target.ScalarAsync<int>( "SELECT COUNT(*) FROM store.orders WHERE total IS NULL" ) );
        Assert.AreEqual( 7, await target.ScalarAsync<int>( "SELECT id FROM store.tally WHERE note = N'kept'" ) );
        Assert.AreEqual( 0, await target.ScalarAsync<int>( "SELECT COUNT(COL_LENGTH('store.orders', 'old')) + COUNT(OBJECT_ID('store.lines'))" ) );
    }

    // On a new environment, once the originals are deleted from the project.
    [TestMethod]
    [DataRow( 1000, DisplayName = "from the start" )]
    [DataRow( 2000, DisplayName = "a later range" )]
    public async Task The_runner_applies_a_squash_in_place_of_the_originals( int from )
    {
        var squash = SquashProject.Compile(
            Generated( await GenerateAsync( from, 2000, Store ) ), 2001, SqlServerTestDatabase.Profile,
            "squash.sql", typeof( SqlServerResourceRunner<> ), "AllSqlFromAsync( cancellationToken )" );

        var original = await SqlServerTestDatabase.CreateAsync();
        await RunAsync( original, Store );

        var squashed = await SqlServerTestDatabase.CreateAsync();
        await RunAsync( squashed, [.. Store.Take( from / 1000 - 1 ), squash] );

        var difference = SqlServerSchemaSnapshot.Difference(
            await SqlServerSchemaSnapshot.ReadAsync( squashed.ConnectionString, default ),
            await SqlServerSchemaSnapshot.ReadAsync( original.ConnectionString, default ) );

        Assert.AreEqual( "", new SqlServerSnapshotCanonicalizer().Canonicalize( difference ) );
    }

    private static async Task RunAsync( SqlServerTestDatabase database, params Type[] migrations )
    {
        await using var services = database.Host( migrations: migrations );
        await services.GetRequiredService<SqlServerMigrationRunner>().RunAsync();
    }

    [TestMethod]
    public async Task The_ledger_decides_when_the_originals_are_deleted()
    {
        var database = await SqlServerTestDatabase.CreateAsync();

        await DeletedOriginals.VerifyAsync<SqlServerMigrationRunner>( ( services, name, configure ) =>
        {
            services.AddSqlServerConnection( database.ConnectionString );
            services.AddSqlServerMigrations( options =>
            {
                options.SchemaName = name;
                configure( options );
            } );
        } );
    }

    [TestMethod]
    public async Task A_range_that_changes_nothing_gives_a_script_without_statements()
    {
        var generated = Generated( await GenerateAsync( 3000, 3000, typeof( CreateStore ), typeof( ComeAndGo ) ) );

        Assert.AreEqual( "-- The squashed migrations made no schema changes.\n", generated.Content );
    }

    [TestMethod]
    public async Task A_login_is_refused()
    {
        var result = await GenerateAsync( 1000, 1000, typeof( CreateLogin ) );

        Assert.Contains( "the login [", ( (SquashGenerationResult.Failed) result ).Detail );
    }

    [TestMethod]
    public async Task A_project_that_ignores_the_scratch_database_is_stopped()
    {
        var live = await SqlServerTestDatabase.CreateAsync();

        var result = await new SqlServerSquashProvider( new SharedServer() ).GenerateAsync(
            Request( live, new Host( _ => live, Store ), 1000, 2000, Store ), default );

        Assert.Contains( "not to the scratch database", ( (SquashGenerationResult.Failed) result ).Detail );
        Assert.IsFalse( await live.TableExistsAsync( "store.orders" ) );
    }

    [TestMethod]
    public async Task The_probe_reads_the_highest_applied_version()
    {
        var live = await SqlServerTestDatabase.CreateAsync();
        var provider = new SqlServerSquashProvider();
        var topology = new Dictionary<string, string> { ["schema-name"] = "ops", ["table-name"] = "history" };

        Assert.AreEqual( 0, await provider.ProbeLastAppliedVersionAsync( live.ConnectionString, topology, default ) );

        await using ( var services = live.Host( options => (options.SchemaName, options.TableName) = ("ops", "history"), migrations: Store ) )
            await services.GetRequiredService<SqlServerMigrationRunner>().RunAsync();

        Assert.AreEqual( 2000, await provider.ProbeLastAppliedVersionAsync( live.ConnectionString, topology, default ) );
    }

    private static async Task<SquashGenerationResult> GenerateAsync( long from, long to, params Type[] migrations )
    {
        // Not the collation of the server.
        var live = SqlServerTestDatabase.At( await SqlServerEphemeralProvisioner.CreateDatabaseAsync(
            SqlServerTestContainer.ConnectionString, new Dictionary<string, string> { ["collation"] = "Latin1_General_CS_AS" }, default ) );

        return await new SqlServerSquashProvider( new SharedServer() ).GenerateAsync(
            Request( live, new Host( SqlServerTestDatabase.At, migrations ), from, to, migrations ), default );
    }

    private static SquashRequest Request(
        SqlServerTestDatabase live, IMigrationHost host, long from, long to, Type[] migrations, Dictionary<string, string> options = null ) => new()
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = live.ConnectionString,
            Descriptors = migrations
                .Select( type => (Type: type, Attribute: type.GetCustomAttributes( false ).OfType<MigrationAttribute>().SingleOrDefault()) )
                .Where( migration => migration.Attribute != null )
                .Select( migration => new MigrationDescriptor( migration.Type, migration.Attribute, [] ) )
                .ToArray(),
            MigrationHost = host,
            Options = new SquashGenerationOptions { LowerBound = from, UpperBound = to },
            ProviderOptions = options ?? []
        };

    private static SquashGenerationResult.Generated Generated( SquashGenerationResult result )
    {
        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( failed.Detail );

        return (SquashGenerationResult.Generated) result;
    }

    private static async Task ApplyAsync( SqlServerTestDatabase database, string script )
    {
        foreach ( var batch in SqlServerBatchSplitter.Split( script ) )
            await database.ExecuteAsync( batch.Text );
    }

    // Databases on the shared server, which takes a second where a container takes ten.
    private sealed class SharedServer : IEphemeralProvisioner
    {
        public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken ) =>
            new SqlServerEphemeralProvisioner.Fixture(
                await SqlServerEphemeralProvisioner.CreateDatabaseAsync( SqlServerTestContainer.ConnectionString, hints, cancellationToken ) );
    }

    private sealed class Host( Func<string, SqlServerTestDatabase> database, Type[] migrations ) : IMigrationHost
    {
        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default ) =>
            Task.FromResult<IServiceProvider>( database( context.ConnectionString ).Host( migrations: migrations ) );
    }
}

public abstract class SqlMigration( SqlServerConnectionFactory connections, params string[] batches ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );

        foreach ( var batch in batches )
        {
            await using var command = new SqlCommand( batch, connection );
            await command.ExecuteNonQueryAsync( cancellationToken );
        }
    }
}

[Migration( 1000, null, null, true, SqlServerTestDatabase.Profile )]
public class CreateStore( SqlServerConnectionFactory connections ) : SqlMigration( connections,
    "CREATE SCHEMA store",
    "CREATE TABLE store.orders (id int PRIMARY KEY, code int NOT NULL UNIQUE, status nvarchar(20) NOT NULL DEFAULT N'it''s new', old int DEFAULT 3 CHECK (old > 1), CONSTRAINT named CHECK (id > 0))",
    "INSERT store.orders (id, code) VALUES (9, 9)",
    "CREATE TABLE store.lines (id int, order_id int REFERENCES store.orders (id))",
    "CREATE TABLE store.stock (id int NOT NULL, amount int)",
    "CREATE TABLE store.tally (id int NOT NULL PRIMARY KEY, note nvarchar(10))",
    "CREATE TABLE store.words (a nvarchar(9) COLLATE SQL_Latin1_General_CP1_CI_AS, b nvarchar(9))",
    "CREATE TABLE store.keyless (id int NOT NULL PRIMARY KEY)",
    "CREATE TRIGGER watch ON DATABASE FOR CREATE_TABLE AS SET NOCOUNT ON",
    "CREATE ROLE clerk",
    "CREATE PROCEDURE store.recent AS SELECT id FROM store.orders" );

[Migration( 2000, null, null, true, SqlServerTestDatabase.Profile )]
public class ChangeStore( SqlServerConnectionFactory connections ) : SqlMigration( connections,
    "DECLARE @sql nvarchar(max) = N''; SELECT @sql += N'ALTER TABLE store.orders DROP CONSTRAINT ' + QUOTENAME(name) + N';' FROM sys.objects WHERE parent_object_id = OBJECT_ID('store.orders') AND type IN ('D', 'C', 'UQ') AND name <> 'named'; EXEC (@sql)",
    "ALTER TABLE store.orders DROP COLUMN old",
    "ALTER TABLE store.orders ADD total decimal(18, 4) NULL",
    "DROP TABLE store.lines",
    "ALTER TABLE store.stock ADD order_id int REFERENCES store.orders (id)",
    "CREATE INDEX by_status ON store.orders (status) INCLUDE (total) WHERE total > 0 WITH (FILLFACTOR = 70)",
    // An existing column cannot become an identity, so DacFx rebuilds the table.
    "DROP TABLE store.tally",
    "CREATE TABLE store.tally (id int IDENTITY NOT NULL PRIMARY KEY, note nvarchar(10))",
    "DECLARE @sql nvarchar(max) = (SELECT N'ALTER TABLE store.keyless DROP CONSTRAINT ' + QUOTENAME(name) FROM sys.key_constraints WHERE parent_object_id = OBJECT_ID('store.keyless')); EXEC (@sql)",
    "GRANT SELECT ON store.orders TO clerk",
    "CREATE SEQUENCE store.numbers START WITH 5",
    "CREATE TYPE store.ids AS TABLE (id int PRIMARY KEY)",
    "ALTER PROCEDURE store.recent AS\r\n-- it's $(literal)\r\nSELECT id, 'a\r\nGO\r\nb' AS text FROM store.orders",
    "CREATE VIEW store.elsewhere AS SELECT name FROM master.sys.objects",
    "EXEC sp_addextendedproperty 'MS_Description', 'All orders', 'SCHEMA', 'store', 'TABLE', 'orders'" );

[Migration( 3000, null, null, true, SqlServerTestDatabase.Profile )]
public class ComeAndGo( SqlServerConnectionFactory connections ) : SqlMigration( connections,
    "CREATE TABLE store.temporary (id int)", "DROP TABLE store.temporary" );

[Migration( 1000, null, null, true, SqlServerTestDatabase.Profile )]
public class CreateLogin( SqlServerConnectionFactory connections ) : SqlMigration( connections,
    // Once per database, because the tests share the server.
    "DECLARE @sql nvarchar(max) = N'CREATE LOGIN ' + QUOTENAME(DB_NAME()) + N' WITH PASSWORD = ''Only4Tests!''; CREATE USER app FOR LOGIN ' + QUOTENAME(DB_NAME()); EXEC (@sql)" );
#endif
