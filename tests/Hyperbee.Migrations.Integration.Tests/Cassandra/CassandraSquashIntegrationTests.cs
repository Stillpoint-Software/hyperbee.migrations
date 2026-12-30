using Cassandra;
using Hyperbee.Migrations.Cassandra.Samples;
using Hyperbee.Migrations.Integration.Tests.Cassandra.Resources;
using Hyperbee.Migrations.Providers.Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Resources;
using Hyperbee.Migrations.Providers.Cassandra.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Samples = Hyperbee.Migrations.Cassandra.Samples.Migrations;

namespace Hyperbee.Migrations.Integration.Tests.Cassandra;

#if INTEGRATIONS

[TestClass]
// Gating (ADR-0031): containers that start in seconds, no image build.
[TestCategory( "Gating" )]
[DoNotParallelize]
public class CassandraSquashIntegrationTests
{
    private static readonly CassandraServerPool Cassandra = new( CassandraEphemeralProvisioner.DefaultImage, 2 );

    // The provider runs the squash on an empty server and compares, so a Generated result also
    // says that the script reproduces the schema.
    [TestMethod]
    public async Task A_squash_from_the_start_creates_the_final_schema()
    {
        var result = await GenerateAsync( 1000, 2000, typeof( CreateStore ), typeof( ChangeStore ) );

        StringAssert.Contains( result.Content, "CREATE KEYSPACE store WITH replication = {'class': 'NetworkTopologyStrategy', 'eu-west': '3'}" );
        StringAssert.Contains( result.Content, "CREATE TYPE store.address" );
        StringAssert.Contains( result.Content, "gc_grace_seconds = 100" );
        Assert.IsFalse( result.Content.Contains( "bloom_filter_fp_chance" ), "an option that has its default value" );
        Assert.IsFalse( result.Content.Contains( "ALTER" ) );
        Assert.IsFalse( result.Content.Contains( "scratch" ), "a table and a keyspace that the range removed" );
        Assert.IsFalse( result.Content.Contains( "ledger" ) );
        CollectionAssert.AreEqual( new long[] { 1000, 2000 }, result.Replaces.ToArray() );
        StringAssert.Contains( result.Diagnostics.Single(), "[Data] store.orders: the squashed migrations added 1 row(s)" );
    }

    [TestMethod]
    public async Task A_later_range_changes_the_schema_that_exists()
    {
        var result = await GenerateAsync( 2000, 2000, typeof( CreateStore ), typeof( ChangeStore ) );

        foreach ( var statement in new[]
        {
            "ALTER TYPE store.address ADD country text;",
            "ALTER TABLE store.orders DROP note;",
            "ALTER TABLE store.orders ADD region text static;",
            "DROP MATERIALIZED VIEW store.by_status;",
            "DROP INDEX store.orders_status;",
            "DROP FUNCTION store.twice(int);",
            "DROP TABLE store.scratch;",
            "DROP KEYSPACE scratch;"
        } )
            StringAssert.Contains( result.Content, statement );

        StringAssert.Contains( result.Content, "CREATE OR REPLACE FUNCTION store.plus" );
        Assert.IsFalse( result.Content.Contains( "CREATE TABLE store.orders" ) );
        Assert.IsFalse( result.Content.Contains( "scratch.inner" ), "it goes with its keyspace" );
    }

    // On a new environment, once the originals are deleted from the project.
    [TestMethod]
    [DataRow( 1000, DisplayName = "from the start" )]
    [DataRow( 2000, DisplayName = "a later range" )]
    public async Task The_runner_applies_a_squash_in_place_of_the_originals( int from )
    {
        Type[] originals = [typeof( CreateStore ), typeof( ChangeStore )];
        var squash = SquashProject.Compile(
            await GenerateAsync( from, 2000, originals ), 2001, CassandraFixture.Profile,
            "squash.cql", typeof( CassandraResourceRunner<> ), "AllCqlFromAsync( cancellationToken )" );

        Assert.AreEqual( await SchemaAfterAsync( originals ), await SchemaAfterAsync( [.. originals.Take( from / 1000 - 1 ), squash] ) );
    }

    private static async Task<string> SchemaAfterAsync( params Type[] migrations )
    {
        await using var server = await Cassandra.ProvisionAsync( null, default );
        await using var services = Services( server.ConnectionString, null, migrations, "migration", "ledger" );

        await services.GetRequiredService<CassandraMigrationRunner>().RunAsync();

        return ( await CassandraSnapshot.ReadAsync( services.GetRequiredService<ISession>(), services.GetRequiredService<CassandraMigrationOptions>() ) ).Render();
    }

    [TestMethod]
    public async Task The_ledger_decides_when_the_originals_are_deleted()
    {
        await using var server = await Cassandra.ProvisionAsync( null, default );

        await DeletedOriginals.VerifyAsync<CassandraMigrationRunner>( ( services, name, configure ) =>
        {
            services.AddSingleton<ICluster>( _ => CassandraClusterFactory.Create( server.ConnectionString ) );
            services.AddSingleton( provider => provider.GetRequiredService<ICluster>().Connect() );
            services.AddCassandraMigrations( options =>
            {
                options.Keyspace = name;
                configure( options );
            } );
        } );
    }

    [TestMethod]
    public async Task A_squash_of_the_sample_runs_on_an_empty_database()
    {
        Type[] sample = [typeof( Samples.CreateInitialSchema ), typeof( Samples.AddSecondaryIndexes ), typeof( Samples.SeedData )];

        var result = (SquashGenerationResult.Generated) await new CassandraSquashProvider( Cassandra ).GenerateAsync( Request( new CassandraMigrationsHost(), 1000, 3000, sample ), default );
        Assert.AreEqual( 2, result.Diagnostics.Count( line => line.StartsWith( "[Data]" ) ) );

        var squash = SquashProject.Compile( result, 3001, CassandraFixture.Profile, "squash.cql", typeof( CassandraResourceRunner<> ), "AllCqlFromAsync( cancellationToken )" );
        var schema = await SchemaAfterAsync( squash );

        StringAssert.Contains( schema, "CREATE TABLE sample.products" );
        StringAssert.Contains( schema, "users_by_email" );
    }

    [TestMethod]
    public async Task A_squash_for_ScyllaDB_has_its_table_options()
    {
        var pool = new CassandraServerPool( "scylladb/scylla:2025.1", 2 );

        var result = await GenerateAsync( pool, 1000, 2000, typeof( CreateScyllaStore ), typeof( ChangeScyllaStore ) );
        StringAssert.Contains( result.Content, "'enabled': 'true'" );
        Assert.IsFalse( result.Content.Contains( "_scylla_cdc_log" ) );

        result = await GenerateAsync( pool, 2000, 2000, typeof( CreateScyllaStore ), typeof( ChangeScyllaStore ) );
        StringAssert.Contains( result.Content, "ALTER TABLE store.orders ADD total decimal;" );
        StringAssert.Contains( result.Content, "CREATE INDEX orders_status ON store.orders" );
    }

    [TestMethod]
    public async Task The_same_migrations_give_the_same_squash()
    {
        var first = await GenerateAsync( 1000, 2000, typeof( CreateStore ), typeof( ChangeStore ) );
        var second = await GenerateAsync( 1000, 2000, typeof( CreateStore ), typeof( ChangeStore ) );

        Assert.AreEqual( first.Content, second.Content );
    }

    [TestMethod]
    public async Task A_range_that_changes_nothing_gives_a_script_without_statements()
    {
        var result = await GenerateAsync( 3000, 3000, typeof( CreateStore ), typeof( DoNothing ) );

        StringAssert.StartsWith( result.Content, "--" );
        StringAssert.StartsWith( result.Diagnostics.Single(), "[Empty]" );
    }

    [TestMethod]
    public async Task A_table_that_a_migration_makes_again_with_another_key_is_refused()
    {
        var result = await RunSquashAsync( Cassandra, 2000, 2000, null, typeof( CreateStore ), typeof( RecreateOrders ) );

        StringAssert.Contains( ( (SquashGenerationResult.Failed) result ).Detail, "changes the primary key of the table `store.orders`" );
    }

    // Without this, the migrations would run on whatever cluster the session reaches.
    [TestMethod]
    public async Task A_project_that_ignores_the_scratch_database_is_stopped()
    {
        using var elsewhere = await CassandraTestServer.Cassandra.ConnectAsync();
        await CassandraTestServer.ClearAsync( elsewhere );

        var failure = await Assert.ThrowsAsync<InvalidOperationException>( () => RunSquashAsync( Cassandra, 1000, 1000, elsewhere, typeof( CreateStore ) ) );

        StringAssert.Contains( failure.Message, "not connected to the scratch database" );

        using var after = await CassandraTestServer.Cassandra.ConnectAsync();
        Assert.AreEqual( 0, after.Execute( "SELECT * FROM system_schema.keyspaces" ).Count( row => !row.GetValue<string>( "keyspace_name" ).StartsWith( "system" ) ) );
    }

    [TestMethod]
    public async Task The_probe_reads_the_highest_applied_version()
    {
        var connection = await CassandraTestServer.Cassandra.ConnectionStringAsync();
        var provider = new CassandraSquashProvider();
        var options = new Dictionary<string, string> { ["keyspace"] = "probe", ["table-name"] = "applied" };

        using ( var session = await CassandraTestServer.Cassandra.ConnectAsync() )
            await CassandraTestServer.ClearAsync( session );

        Assert.AreEqual( 0, await provider.ProbeLastAppliedVersionAsync( connection, options, default ), "no ledger" );

        await using var services = Services( connection, null, [typeof( CreateStore ), typeof( DoNothing )], "probe", "applied" );
        await services.GetRequiredService<CassandraMigrationRunner>().RunAsync();

        Assert.AreEqual( 3000, await provider.ProbeLastAppliedVersionAsync( connection, options, default ) );
    }

    // ---- helpers ------------------------------------------------------------

    private static Task<SquashGenerationResult.Generated> GenerateAsync( long from, long to, params Type[] migrations ) =>
        GenerateAsync( Cassandra, from, to, migrations );

    private static async Task<SquashGenerationResult.Generated> GenerateAsync( CassandraServerPool pool, long from, long to, params Type[] migrations )
    {
        var result = await RunSquashAsync( pool, from, to, null, migrations );

        return result as SquashGenerationResult.Generated
            ?? throw new AssertFailedException( ( (SquashGenerationResult.Failed) result ).Detail );
    }

    private static Task<SquashGenerationResult> RunSquashAsync( CassandraServerPool pool, long from, long to, ISession session, params Type[] migrations ) =>
        new CassandraSquashProvider( pool ).GenerateAsync( Request( new TestHost( session, migrations ), from, to, migrations ), default );

    private static SquashRequest Request( IMigrationHost host, long from, long to, Type[] migrations ) => new()
    {
        MigrationHost = host,
        FromVersion = from,
        ToVersion = to,
        SquashName = "Squash",
        ConnectionString = "",
        Options = new SquashGenerationOptions(),
        Descriptors = migrations
            .Select( type => new MigrationDescriptor( type, (MigrationAttribute) Attribute.GetCustomAttribute( type, typeof( MigrationAttribute ) ), [] ) )
            .ToArray()
    };

    private static ServiceProvider Services( string connectionString, ISession session, Type[] migrations, string keyspace, string table )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
        services.AddSingleton<ICluster>( _ => CassandraClusterFactory.Create( connectionString ) );

        // A session that the test passes in stays open: two builds share it, and the container
        // disposes only what it creates.
        if ( session != null )
            services.AddSingleton( session );
        else
            services.AddSingleton( provider => provider.GetRequiredService<ICluster>().Connect() );

        services.AddCassandraMigrations( options =>
        {
            options.Keyspace = keyspace;
            options.TableName = table;
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( CassandraFixture.Profile );
        } );
        return services.BuildServiceProvider();
    }

    private sealed class TestHost( ISession session, Type[] migrations ) : IMigrationHost
    {
        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default ) =>
            Task.FromResult<IServiceProvider>( Services( context.ConnectionString, session, migrations, "migration", "ledger" ) );
    }

    private sealed class MigrationSet( Type[] types ) : System.Reflection.Assembly
    {
        public override Type[] GetTypes() => types;
    }
}

public abstract class CqlMigration( ISession session, params string[] statements ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        foreach ( var statement in statements )
            await session.ExecuteAsync( new SimpleStatement( statement ) );
    }
}

[Migration( 1000, null, null, true, CassandraFixture.Profile )]
public class CreateStore( ISession session ) : CqlMigration( session,
    // More replicas than the scratch server has nodes, as in a real cluster.
    "CREATE KEYSPACE store WITH replication = {'class': 'NetworkTopologyStrategy', 'eu-west': 3}",
    "CREATE KEYSPACE scratch WITH replication = {'class': 'SimpleStrategy', 'replication_factor': 1}",
    "CREATE TABLE scratch.inner (id int PRIMARY KEY)",
    "CREATE TYPE store.address (street text, zip int)",
    "CREATE FUNCTION store.plus(a int, b int) CALLED ON NULL INPUT RETURNS int LANGUAGE java AS 'return a + b;'",
    "CREATE FUNCTION store.twice(a int) CALLED ON NULL INPUT RETURNS int LANGUAGE java AS 'return 2 * a;'",
    "CREATE AGGREGATE store.total(int) SFUNC plus STYPE int INITCOND 0",
    "CREATE TABLE store.scratch (id int PRIMARY KEY)",
    "CREATE TABLE store.orders (id int, line int, status text, note text, ship_to frozen<address>, PRIMARY KEY (id, line)) WITH CLUSTERING ORDER BY (line DESC) AND comment = 'orders; and more' AND gc_grace_seconds = 50",
    "CREATE INDEX orders_status ON store.orders (status)",
    "CREATE MATERIALIZED VIEW store.by_status AS SELECT id, line, status FROM store.orders WHERE status IS NOT NULL AND id IS NOT NULL AND line IS NOT NULL PRIMARY KEY (status, id, line)" );

// One change of each kind that Cassandra can make to a schema that exists.
[Migration( 2000, null, null, true, CassandraFixture.Profile )]
public class ChangeStore( ISession session ) : CqlMigration( session,
    "DROP KEYSPACE scratch",
    "DROP TABLE store.scratch",
    "DROP MATERIALIZED VIEW store.by_status",
    "DROP INDEX store.orders_status",
    "DROP FUNCTION store.twice",
    "CREATE OR REPLACE FUNCTION store.plus(a int, b int) CALLED ON NULL INPUT RETURNS int LANGUAGE java AS $$ int sum = a + b; return sum; $$",
    "ALTER TYPE store.address ADD country text",
    "ALTER TABLE store.orders DROP note",
    "ALTER TABLE store.orders ADD total decimal",
    "ALTER TABLE store.orders ADD region text static",
    "ALTER TABLE store.orders ADD \"Mixed\" text",
    "ALTER TABLE store.orders WITH gc_grace_seconds = 100 AND comment = '' AND default_time_to_live = 86400",
    "CREATE CUSTOM INDEX orders_total ON store.orders (total) USING 'StorageAttachedIndex'",
    "CREATE MATERIALIZED VIEW store.by_total AS SELECT id, line, total, \"Mixed\" FROM store.orders WHERE total IS NOT NULL AND id IS NOT NULL AND line IS NOT NULL PRIMARY KEY (total, id, line) WITH gc_grace_seconds = 200",
    "INSERT INTO store.orders (id, line, status) VALUES (1, 1, 'new')" );

[Migration( 3000, null, null, true, CassandraFixture.Profile )]
public class DoNothing : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}

[Migration( 2000, null, null, true, CassandraFixture.Profile )]
public class RecreateOrders( ISession session ) : CqlMigration( session,
    "DROP MATERIALIZED VIEW store.by_status",
    "DROP TABLE store.orders",
    "CREATE TABLE store.orders (id int PRIMARY KEY, status text)" );

[Migration( 1000, null, null, true, CassandraFixture.Profile )]
public class CreateScyllaStore( ISession session ) : CqlMigration( session,
    "CREATE KEYSPACE store WITH replication = {'class': 'NetworkTopologyStrategy', 'eu-west': 1} AND tablets = {'enabled': false}",
    "CREATE TABLE store.orders (id int PRIMARY KEY, status text) WITH cdc = {'enabled': true}" );

[Migration( 2000, null, null, true, CassandraFixture.Profile )]
public class ChangeScyllaStore( ISession session ) : CqlMigration( session,
    "ALTER TABLE store.orders ADD total decimal",
    "CREATE INDEX orders_status ON store.orders (status)" );

#endif
