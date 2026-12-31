using Hyperbee.Migrations.Integration.Tests.MySql.Resources;
using Hyperbee.Migrations.MySql.Samples;
using Hyperbee.Migrations.Providers.MySql;
using Hyperbee.Migrations.Providers.MySql.Resources;
using Hyperbee.Migrations.Providers.MySql.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace Hyperbee.Migrations.Integration.Tests.MySql;

#if INTEGRATIONS

public abstract partial class MySqlIntegrationTests
{
    private static readonly Type[] Shop = [typeof( CreateShop ), typeof( ChangeShop )];

    [TestMethod]
    public async Task A_squash_of_the_sample_runs_on_an_empty_database()
    {
        // The real provisioner, as the CLI uses it.
        var generated = Generated( await new MySqlSquashProvider().GenerateAsync(
            Request( new MySqlMigrationsHost(), 1000, 3000, typeof( MySqlMigrationsHost ).Assembly.GetTypes() ), default ) );

        Assert.Contains( "[Data] users", string.Join( "\n", generated.Diagnostics ) );

        await ExecuteAsync( generated.Content );
        Assert.AreEqual( 0, await ScalarAsync( "SELECT COUNT(*) FROM users" ) );
    }

    [TestMethod]
    public async Task A_squash_from_the_start_creates_the_final_schema()
    {
        var generated = Generated( await SquashAsync( 1000, 2000, Shop ) );

        Assert.Contains( "decimal(18,4)", generated.Content );
        Assert.Contains( "AUTO_INCREMENT=1000", generated.Content );
        Assert.DoesNotContain( "DEFINER=", generated.Content );
        Assert.DoesNotContain( "squash_", generated.Content );
        Assert.DoesNotContain( "migration_ledger", generated.Content );
        Assert.Contains( "[Data] tag: the squashed migrations added 2 row(s)", string.Join( "\n", generated.Diagnostics ) );
    }

    [TestMethod]
    public async Task A_later_range_changes_the_tables_and_keeps_their_rows()
    {
        var generated = Generated( await SquashAsync( 2000, 2000, Shop ) );
        Assert.Contains( "[Data] customer: rows from before the range lose old", string.Join( "\n", generated.Diagnostics ) );

        await RunAsync( typeof( CreateShop ) );
        await ExecuteAsync( "INSERT INTO orders (id, customer_id, code, total, a, b, c) VALUES (1, 1, 'é', 12.34, 1, 2, 3)" );
        await ExecuteAsync( generated.Content );

        Assert.AreEqual( 1, await ScalarAsync( "SELECT COUNT(*) FROM orders WHERE total = 12.34 AND code = 'é' AND a = 1 AND b = '2'" ) );
        Assert.AreEqual( 1, await ScalarAsync( "SELECT @@foreign_key_checks" ) );
    }

    // On a new environment, once the originals are deleted from the project.
    [TestMethod]
    [DataRow( 1000, DisplayName = "from the start" )]
    [DataRow( 2000, DisplayName = "a later range" )]
    public async Task The_runner_applies_a_squash_in_place_of_the_originals( int from )
    {
        var squash = SquashProject.Compile(
            Generated( await SquashAsync( from, 2000, Shop ) ), 2001, MySqlFixture.Profile,
            "squash.sql", typeof( MySqlResourceRunner<> ), "AllSqlFromAsync( cancellationToken )" );

        await RunAsync( Shop );
        var original = await SnapshotAsync();

        await Setup(); // another database
        await RunAsync( [.. Shop.Take( from / 1000 - 1 ), squash] );

        Assert.AreEqual( "", MySqlSnapshot.Compare( original, await SnapshotAsync() ) );
    }

    private async Task<MySqlSnapshot> SnapshotAsync()
    {
        await using var connection = await _dataSource.OpenConnectionAsync();
        return await MySqlSnapshot.ReadAsync( connection, default );
    }

    [TestMethod]
    public Task The_ledger_decides_when_the_originals_are_deleted() => DeletedOriginals.VerifyAsync<MySqlMigrationRunner>( ( services, name, configure ) =>
    {
        services.AddSingleton( _dataSource );
        services.AddMySqlMigrations( options =>
        {
            options.TableName = name;
            options.LockName = $"{name}_lock";
            configure( options );
        } );
    } );

    [TestMethod]
    public async Task A_range_that_changes_nothing_gives_a_script_without_statements() =>
        Assert.AreEqual(
            "-- The squashed migrations made no schema changes.\n",
            Generated( await SquashAsync( 3000, 3000, typeof( CreateShop ), typeof( ComeAndGo ) ) ).Content );

    [TestMethod]
    [DoNotParallelize] // accounts belong to the server, which the tests share
    public async Task An_account_is_refused() =>
        Assert.Contains( "accounts or privileges", Failure( await SquashAsync( 1000, 1000, typeof( CreateAccount ) ) ) );

    [TestMethod]
    public async Task A_project_that_ignores_the_scratch_database_is_stopped()
    {
        var result = await new MySqlSquashProvider( new SharedServer( ServerConnectionString ) ).GenerateAsync(
            Request( new ShopHost( _ => _dataSource.ConnectionString, Shop ), 1000, 2000, Shop ), default );

        Assert.Contains( "not to the scratch database", Failure( result ) );
        Assert.AreEqual( 0, await TableCountAsync( "orders" ) );
    }

    [TestMethod]
    public async Task The_squash_probe_reads_the_highest_applied_version()
    {
        var provider = new MySqlSquashProvider();
        var topology = new Dictionary<string, string> { ["table-name"] = "history" };

        Assert.AreEqual( 0, await provider.ProbeLastAppliedVersionAsync( LiveConnectionString, topology, default ) );
        await RunAsync( options => options.TableName = "history", typeof( CreateWidgets ), typeof( SeedWidgets ) );
        Assert.AreEqual( 2000, await provider.ProbeLastAppliedVersionAsync( LiveConnectionString, topology, default ) );
    }

    // A data source hides the password.
    private string LiveConnectionString =>
        new MySqlConnectionStringBuilder( ServerConnectionString ) { Database = new MySqlConnectionStringBuilder( _dataSource.ConnectionString ).Database }.ConnectionString;

    private Task<SquashGenerationResult> SquashAsync( long from, long to, params Type[] migrations ) =>
        new MySqlSquashProvider( new SharedServer( ServerConnectionString ) ).GenerateAsync(
            Request( new ShopHost( connectionString => connectionString, migrations ), from, to, migrations ), default );

    private SquashRequest Request( IMigrationHost host, long from, long to, Type[] migrations ) => new()
    {
        SquashName = "Squash",
        FromVersion = from,
        ToVersion = to,
        ConnectionString = LiveConnectionString,
        Descriptors = migrations
            .Select( type => (Type: type, Attribute: (MigrationAttribute) Attribute.GetCustomAttribute( type, typeof( MigrationAttribute ) )) )
            .Where( migration => migration.Attribute != null )
            .Select( migration => new MigrationDescriptor( migration.Type, migration.Attribute, [] ) )
            .ToArray(),
        MigrationHost = host,
        Options = new SquashGenerationOptions { LowerBound = from, UpperBound = to },
        ProviderOptions = new Dictionary<string, string>()
    };

    private static SquashGenerationResult.Generated Generated( SquashGenerationResult result )
    {
        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( failed.Detail );

        return (SquashGenerationResult.Generated) result;
    }

    private static string Failure( SquashGenerationResult result ) => ( (SquashGenerationResult.Failed) result ).Detail;

    // Databases on the shared server, which takes a moment where a container takes ten seconds.
    private sealed class SharedServer( string connectionString ) : IEphemeralProvisioner
    {
        public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken ) =>
            new MySqlEphemeralProvisioner.Fixture( await MySqlEphemeralProvisioner.CreateDatabaseAsync( connectionString, hints, cancellationToken ) );
    }

    private sealed class ShopHost( Func<string, string> connectionString, Type[] migrations ) : IMigrationHost
    {
        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default )
        {
            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddLogging();
            services.AddSingleton( new MySqlDataSource( connectionString( context.ConnectionString ) ) );
            services.AddMySqlMigrations( options =>
            {
                options.Assemblies.Add( new MigrationSet( migrations ) );
                options.Profiles.Add( MySqlFixture.Profile );
            } );
            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }
}

public abstract class MySqlStatements( MySqlDataSource dataSource, params string[] statements ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );

        foreach ( var statement in statements )
        {
            // MariaDB has sequences and MySQL has not.
            if ( statement.Contains( "SEQUENCE" ) && !connection.ServerVersion.Contains( "MariaDB" ) )
                continue;

            await using var command = new MySqlCommand( statement, connection );
            await command.ExecuteNonQueryAsync( cancellationToken );
        }
    }
}

[Migration( 1000, null, null, true, MySqlFixture.Profile )]
public class CreateShop( MySqlDataSource dataSource ) : MySqlStatements( dataSource,
    "CREATE TABLE customer (id int AUTO_INCREMENT PRIMARY KEY, name varchar(50), old int, KEY by_old (old), CONSTRAINT old_positive CHECK (old > 0)) COMMENT = 'x'",
    "INSERT INTO customer (name, old) VALUES ('first', 1)",
    "CREATE TABLE orders (id int PRIMARY KEY, customer_id int, code varchar(10), total decimal(10,2), a int, b int, c int, CONSTRAINT to_customer FOREIGN KEY (customer_id) REFERENCES customer (id)) DEFAULT CHARSET = latin1",
    "CREATE TABLE doomed (id int PRIMARY KEY, customer_id int, FOREIGN KEY (customer_id) REFERENCES customer (id))",
    "CREATE VIEW spend AS SELECT customer_id, SUM(total) AS total FROM orders GROUP BY customer_id",
    "CREATE PROCEDURE recent() SELECT id FROM orders",
    "CREATE TRIGGER first_one BEFORE INSERT ON orders FOR EACH ROW SET NEW.a = IFNULL(NEW.a, 0)" );

[Migration( 2000, null, null, true, MySqlFixture.Profile )]
public class ChangeShop( MySqlDataSource dataSource ) : MySqlStatements( dataSource,
    "ALTER TABLE customer DROP CONSTRAINT old_positive, DROP KEY by_old, DROP COLUMN old, COMMENT = '', ADD COLUMN `odd``name, (x)` varchar(20) NOT NULL DEFAULT 'a,b' COMMENT 'it''s; -- one\nline' FIRST",
    "DROP TABLE doomed",
    "ALTER TABLE orders DROP FOREIGN KEY to_customer",
    "ALTER TABLE orders CONVERT TO CHARACTER SET utf8mb4",
    "ALTER TABLE orders MODIFY total decimal(18,4) NOT NULL, MODIFY b varchar(9) AFTER c, ADD at timestamp NULL AFTER id, ADD UNIQUE KEY by_code (code), ADD CONSTRAINT to_customer FOREIGN KEY (customer_id) REFERENCES customer (id) ON DELETE CASCADE, ADD CONSTRAINT total_positive CHECK (total > 0)",
    "CREATE TABLE tag (id int AUTO_INCREMENT PRIMARY KEY, word varchar(20) COLLATE utf8mb4_bin, size int GENERATED ALWAYS AS (CHAR_LENGTH(word)) STORED, FULLTEXT KEY words (word))",
    "INSERT INTO tag (word) VALUES ('a'), ('b')",
    "CREATE TABLE numbered (id int AUTO_INCREMENT PRIMARY KEY) AUTO_INCREMENT = 1000",
    "CREATE TABLE measure (id int, day int) PARTITION BY RANGE (day) (PARTITION p1 VALUES LESS THAN (10), PARTITION p2 VALUES LESS THAN MAXVALUE)",
    "CREATE SEQUENCE ticket START WITH 5",
    "CREATE FUNCTION twice(n int) RETURNS int DETERMINISTIC RETURN n * 2",
    "CREATE VIEW z_base AS SELECT id, twice(id) AS doubled FROM orders",
    "CREATE VIEW a_top AS SELECT doubled FROM z_base",
    "DROP PROCEDURE recent",
    "SET SESSION sql_mode = 'ANSI_QUOTES'",
    "CREATE PROCEDURE recent() BEGIN /* it's */ SELECT \"id\", 'a;b\nc' FROM orders; END -- done",
    "SET SESSION sql_mode = DEFAULT",
    "CREATE TRIGGER before_first BEFORE INSERT ON orders FOR EACH ROW PRECEDES first_one SET NEW.c = IFNULL(NEW.c, 1)",
    "CREATE EVENT nightly ON SCHEDULE EVERY 1 DAY STARTS '2030-01-01 00:00:00' DO DELETE FROM tag WHERE id < 0" );

[Migration( 3000, null, null, true, MySqlFixture.Profile )]
public class ComeAndGo( MySqlDataSource dataSource ) : MySqlStatements( dataSource,
    "CREATE TABLE temporary_one (id int)", "DROP TABLE temporary_one" );

[Migration( 1000, null, null, true, MySqlFixture.Profile )]
public class CreateAccount( MySqlDataSource dataSource ) : MySqlStatements( dataSource,
    "CREATE USER IF NOT EXISTS clerk IDENTIFIED BY 'Only4Tests!'",
    "CREATE TABLE secret (id int)",
    "GRANT SELECT ON secret TO clerk" );

#endif
