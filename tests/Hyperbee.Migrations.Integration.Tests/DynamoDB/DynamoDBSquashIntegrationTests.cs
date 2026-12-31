using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hyperbee.Migrations.DynamoDB.Samples;
using Hyperbee.Migrations.Integration.Tests.DynamoDB.Resources;
using Hyperbee.Migrations.Providers.DynamoDB;
using Hyperbee.Migrations.Providers.DynamoDB.Resources;
using Hyperbee.Migrations.Providers.DynamoDB.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Samples = Hyperbee.Migrations.DynamoDB.Samples.Migrations;

namespace Hyperbee.Migrations.Integration.Tests.DynamoDB;

#if INTEGRATIONS

[TestClass]
// Gating (ADR-0031): one light container, no image build.
[TestCategory( "Gating" )]
public class DynamoDBSquashIntegrationTests
{
    // The provider builds the squash a second time and compares, so a Generated result also
    // says that the script reproduces the tables.
    [TestMethod]
    public async Task A_squash_from_the_start_creates_the_final_tables()
    {
        var result = await GenerateAsync( 1000, 2000, typeof( CreateOrders ), typeof( ChangeOrders ) );

        StringAssert.Contains( result.Content, "CREATE TABLE orders {" );
        StringAssert.Contains( result.Content, "by_total" );
        StringAssert.Contains( result.Content, "UPDATE TIME TO LIVE orders" );
        Assert.IsFalse( result.Content.Contains( "-1" ), "a limit that is not set" );
        Assert.IsFalse( result.Content.Contains( "by_customer" ), "an index the range removed" );
        Assert.IsFalse( result.Content.Contains( "scratch" ), "a table the range removed" );
        Assert.IsFalse( result.Content.Contains( DynamoDBMigrationOptions.DefaultMigrationTable ) );
        CollectionAssert.AreEqual( new long[] { 1000, 2000 }, result.Replaces.ToArray() );
        StringAssert.Contains( result.Diagnostics.Single(), "[Data] orders: the squashed migrations added 1 item(s)" );
    }

    // DynamoDB Local forgets these, so they can only come from the requests.
    [TestMethod]
    public async Task Settings_that_the_scratch_database_forgets_are_kept()
    {
        var result = await GenerateAsync( 1000, 2000, typeof( CreateOrders ), typeof( ChangeOrders ) );

        StringAssert.Contains( result.Content, "\"KMSMasterKeyId\": \"alias/orders\"" );
        StringAssert.Contains( result.Content, "STANDARD_INFREQUENT_ACCESS" );
        StringAssert.Contains( result.Content, "\"Value\": \"billing\"" );
    }

    [TestMethod]
    public async Task A_later_range_changes_the_tables_that_exist()
    {
        var result = await GenerateAsync( 2000, 2000, typeof( CreateOrders ), typeof( ChangeOrders ) );

        Assert.IsFalse( result.Content.Contains( "CREATE TABLE" ) );
        StringAssert.Contains( result.Content, "UPDATE TABLE orders" );
        StringAssert.Contains( result.Content, "\"BillingMode\": \"PROVISIONED\"" );
        StringAssert.Contains( result.Content, "DROP TABLE scratch;" );
    }

    // On a new environment, once the originals are deleted from the project.
    [TestMethod]
    [DataRow( 1000, DisplayName = "from the start" )]
    [DataRow( 2000, DisplayName = "a later range" )]
    public async Task The_runner_applies_a_squash_in_place_of_the_originals( int from )
    {
        Type[] originals = [typeof( CreateOrders ), typeof( ChangeOrders )];
        var squash = SquashProject.Compile(
            await GenerateAsync( from, 2000, originals ), 2001, DynamoDBFixture.Profile,
            "squash.pql", typeof( DynamoDBResourceRunner<> ), "StatementsFromAsync( \"squash.pql\", cancellationToken )" );

        Assert.AreEqual( await TablesAfterAsync( originals ), await TablesAfterAsync( [.. originals.Take( from / 1000 - 1 ), squash] ) );
    }

    // The traffic has the settings that DynamoDB Local forgets.
    private static async Task<string> TablesAfterAsync( params Type[] migrations )
    {
        var connection = await DynamoDBTestDatabase.CreateAsync();
        using var client = DynamoDBClientFactory.Create( connection );
        using var traffic = ScratchTraffic.Watch( client.Config.ServiceURL );
        await using var services = Services( connection, null, migrations, "ledger" );

        await services.GetRequiredService<DynamoDBMigrationRunner>().RunAsync();

        return DynamoDBSquashScript.Render( await DynamoDBSnapshot.ReadAsync( client, traffic.Requests, "ledger", default ) );
    }

    [TestMethod]
    public async Task The_ledger_decides_when_the_originals_are_deleted()
    {
        var connection = await DynamoDBTestDatabase.CreateAsync();

        await DeletedOriginals.VerifyAsync<DynamoDBMigrationRunner>( ( services, name, configure ) =>
        {
            services.AddSingleton<IAmazonDynamoDB>( _ => DynamoDBClientFactory.Create( connection ) );
            services.AddDynamoDBMigrations( options =>
            {
                options.TableName = name;
                configure( options );
            } );
        } );
    }

    [TestMethod]
    public async Task A_squash_of_the_sample_runs_on_an_empty_database()
    {
        Type[] sample = [typeof( Samples.CreateInitialSchema ), typeof( Samples.AddSecondaryIndexes ), typeof( Samples.SeedData )];

        // The real provisioner, as the CLI uses it.
        var result = (SquashGenerationResult.Generated) await new DynamoDBSquashProvider().GenerateAsync( new SquashRequest
        {
            MigrationHost = new DynamoDBMigrationsHost(),
            FromVersion = 1000,
            ToVersion = 3000,
            SquashName = "Squash",
            ConnectionString = "",
            Options = new SquashGenerationOptions(),
            Descriptors = sample.Select( MigrationDescriptorFor ).ToArray()
        }, default );

        Assert.AreEqual( 2, result.Diagnostics.Count( line => line.StartsWith( "[Data]" ) ) );

        var squash = SquashProject.Compile( result, 3001, DynamoDBFixture.Profile, "squash.pql", typeof( DynamoDBResourceRunner<> ), "StatementsFromAsync( \"squash.pql\", cancellationToken )" );
        var tables = await TablesAfterAsync( squash );

        StringAssert.Contains( tables, "by_email" );
        StringAssert.Contains( tables, "sample_products" );
    }

    [TestMethod]
    public async Task The_same_migrations_give_the_same_squash()
    {
        var first = await GenerateAsync( 1000, 2000, typeof( CreateOrders ), typeof( ChangeOrders ) );
        var second = await GenerateAsync( 1000, 2000, typeof( CreateOrders ), typeof( ChangeOrders ) );

        Assert.AreEqual( first.Content, second.Content );
    }

    [TestMethod]
    public async Task A_range_that_changes_nothing_gives_a_script_without_statements()
    {
        var result = await GenerateAsync( 3000, 3000, typeof( CreateOrders ), typeof( ChangeOrders ), typeof( DoNothing ) );

        StringAssert.StartsWith( result.Content, "--" );
        StringAssert.StartsWith( result.Diagnostics.Single(), "[Empty]" );
    }

    [TestMethod]
    public async Task A_change_that_DynamoDB_cannot_make_in_place_is_refused()
    {
        var result = await RunSquashAsync( 2000, 2000, null, typeof( CreateOrders ), typeof( RecreateOrders ) );

        StringAssert.Contains( ( (SquashGenerationResult.Failed) result ).Detail, "changes KeySchema of the table `orders`" );
    }

    [TestMethod]
    public async Task A_setting_that_cannot_be_carried_is_refused()
    {
        var result = await RunSquashAsync( 1000, 1000, null, typeof( WarmIndex ) );

        StringAssert.Contains( ( (SquashGenerationResult.Failed) result ).Detail, "WarmThroughput" );
    }

    // Without this, the migrations would run on whatever account the client reaches.
    [TestMethod]
    [DataRow( false, DisplayName = "the registered client" )]
    [DataRow( true, DisplayName = "a client that a migration creates" )]
    public async Task A_project_that_ignores_the_scratch_database_is_stopped( bool inMigration )
    {
        IAmazonDynamoDB Elsewhere() => new AmazonDynamoDBClient( "key", "secret", new AmazonDynamoDBConfig { ServiceURL = "http://127.0.0.1:1", MaxErrorRetry = 0 } );
        CallsElsewhere.Client = Elsewhere;

        var failure = await Assert.ThrowsAsync<InvalidOperationException>( () => inMigration
            ? RunSquashAsync( 1000, 1000, null, typeof( CallsElsewhere ) )
            : RunSquashAsync( 1000, 1000, Elsewhere, typeof( CreateOrders ) ) );

        StringAssert.Contains( failure.Message, "not on the scratch database" );
    }

    [TestMethod]
    public async Task The_probe_reads_the_highest_applied_version()
    {
        var connection = await DynamoDBTestDatabase.CreateAsync();
        var provider = new DynamoDBSquashProvider();
        var options = new Dictionary<string, string> { ["table-name"] = "ledger" };

        Assert.AreEqual( 0, await provider.ProbeLastAppliedVersionAsync( connection, options, default ), "no ledger" );

        await using var services = Services( connection, null, [typeof( CreateOrders ), typeof( DoNothing )], "ledger" );
        await services.GetRequiredService<DynamoDBMigrationRunner>().RunAsync();

        Assert.AreEqual( 3000, await provider.ProbeLastAppliedVersionAsync( connection, options, default ) );
    }

    [TestMethod]
    public async Task The_built_in_scratch_container_works()
    {
        var result = await new DynamoDBSquashProvider().GenerateAsync( Request( 1000, 2000, null, typeof( CreateOrders ), typeof( ChangeOrders ) ), default );

        Assert.IsInstanceOfType<SquashGenerationResult.Generated>( result );
    }

    // ---- helpers ------------------------------------------------------------

    private static async Task<SquashGenerationResult.Generated> GenerateAsync( long from, long to, params Type[] migrations )
    {
        var result = await RunSquashAsync( from, to, null, migrations );

        return result as SquashGenerationResult.Generated
            ?? throw new AssertFailedException( ( (SquashGenerationResult.Failed) result ).Detail );
    }

    private static Task<SquashGenerationResult> RunSquashAsync( long from, long to, Func<IAmazonDynamoDB> client, params Type[] migrations ) =>
        new DynamoDBSquashProvider( new SharedContainer() ).GenerateAsync( Request( from, to, client, migrations ), default );

    private static SquashRequest Request( long from, long to, Func<IAmazonDynamoDB> client, params Type[] migrations ) => new()
    {
        MigrationHost = new TestHost( client, migrations ),
        FromVersion = from,
        ToVersion = to,
        SquashName = "Squash",
        ConnectionString = "",
        Options = new SquashGenerationOptions(),
        Descriptors = migrations.Select( MigrationDescriptorFor ).ToArray()
    };

    private static MigrationDescriptor MigrationDescriptorFor( Type type ) =>
        new( type, (MigrationAttribute) Attribute.GetCustomAttribute( type, typeof( MigrationAttribute ) ), [] );

    private static ServiceProvider Services( string connectionString, Func<IAmazonDynamoDB> client, Type[] migrations, string table )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
        services.AddSingleton( _ => client?.Invoke() ?? DynamoDBClientFactory.Create( connectionString ) );
        services.AddDynamoDBMigrations( options =>
        {
            options.TableName = table;
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( DynamoDBFixture.Profile );
        } );
        return services.BuildServiceProvider();
    }

    private sealed class TestHost( Func<IAmazonDynamoDB> client, Type[] migrations ) : IMigrationHost
    {
        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default ) =>
            Task.FromResult<IServiceProvider>( Services( context.ConnectionString, client, migrations, DynamoDBMigrationOptions.DefaultMigrationTable ) );
    }

    private sealed class MigrationSet( Type[] types ) : System.Reflection.Assembly
    {
        public override Type[] GetTypes() => types;
    }

    // A new database in the container that the other tests use.
    private sealed class SharedContainer : IEphemeralProvisioner
    {
        public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken ) =>
            new Fixture( await DynamoDBTestDatabase.CreateAsync() );

        private sealed record Fixture( string ConnectionString ) : IEphemeralFixture
        {
            public IReadOnlyDictionary<string, string> Metadata { get; } = new Dictionary<string, string>();
            public ValueTask DisposeAsync() => default;
        }
    }
}

public abstract class OrdersMigration( IAmazonDynamoDB client ) : Migration
{
    protected IAmazonDynamoDB Client { get; } = client;

    protected Task CreateAsync( string table, string key, Action<CreateTableRequest> configure = null )
    {
        var request = new CreateTableRequest
        {
            TableName = table,
            AttributeDefinitions = [new AttributeDefinition( key, ScalarAttributeType.S )],
            KeySchema = [new KeySchemaElement( key, KeyType.HASH )],
            BillingMode = BillingMode.PAY_PER_REQUEST
        };
        configure?.Invoke( request );
        return Client.CreateTableAsync( request );
    }
}

[Migration( 1000, null, null, true, DynamoDBFixture.Profile )]
public class CreateOrders( IAmazonDynamoDB client ) : OrdersMigration( client )
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await CreateAsync( "scratch", "id" );
        await CreateAsync( "orders", "id", request =>
        {
            request.AttributeDefinitions.Add( new AttributeDefinition( "customer", ScalarAttributeType.S ) );
            request.AttributeDefinitions.Add( new AttributeDefinition( "status", ScalarAttributeType.S ) );
            request.GlobalSecondaryIndexes =
            [
                new GlobalSecondaryIndex
                {
                    IndexName = "by_customer",
                    KeySchema = [new KeySchemaElement( "customer", KeyType.HASH )],
                    Projection = new Projection { ProjectionType = ProjectionType.ALL }
                },
                new GlobalSecondaryIndex
                {
                    IndexName = "by_status",
                    KeySchema = [new KeySchemaElement( "status", KeyType.HASH )],
                    Projection = new Projection { ProjectionType = ProjectionType.ALL }
                }
            ];
            request.Tags = [new Amazon.DynamoDBv2.Model.Tag { Key = "team", Value = "billing" }];
            request.StreamSpecification = new StreamSpecification { StreamEnabled = true, StreamViewType = StreamViewType.KEYS_ONLY };
        } );
    }
}

// One change of each kind that DynamoDB can make to a table that exists.
[Migration( 2000, null, null, true, DynamoDBFixture.Profile )]
public class ChangeOrders( IAmazonDynamoDB client ) : OrdersMigration( client )
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await Client.DeleteTableAsync( "scratch", cancellationToken );

        await UpdateAsync( new() { GlobalSecondaryIndexUpdates = [new() { Delete = new() { IndexName = "by_customer" } }] } );
        await UpdateAsync( new()
        {
            BillingMode = BillingMode.PROVISIONED,
            ProvisionedThroughput = new ProvisionedThroughput( 5, 6 ),
            GlobalSecondaryIndexUpdates = [new() { Update = new() { IndexName = "by_status", ProvisionedThroughput = new ProvisionedThroughput( 7, 8 ) } }]
        } );
        await UpdateAsync( new()
        {
            AttributeDefinitions = [new AttributeDefinition( "total", ScalarAttributeType.N )],
            GlobalSecondaryIndexUpdates =
            [
                new()
                {
                    Create = new()
                    {
                        IndexName = "by_total",
                        KeySchema = [new KeySchemaElement( "total", KeyType.HASH )],
                        Projection = new Projection { ProjectionType = ProjectionType.INCLUDE, NonKeyAttributes = ["b", "a"] },
                        ProvisionedThroughput = new ProvisionedThroughput( 2, 3 )
                    }
                }
            ]
        } );
        await UpdateAsync( new() { StreamSpecification = new StreamSpecification { StreamEnabled = false } } );
        await UpdateAsync( new() { StreamSpecification = new StreamSpecification { StreamEnabled = true, StreamViewType = StreamViewType.NEW_IMAGE } } );
        await UpdateAsync( new() { SSESpecification = new SSESpecification { Enabled = true, SSEType = SSEType.KMS, KMSMasterKeyId = "alias/orders" } } );
        await UpdateAsync( new() { TableClass = TableClass.STANDARD_INFREQUENT_ACCESS } );
        await UpdateAsync( new() { DeletionProtectionEnabled = true } );

        await Client.UpdateTimeToLiveAsync( new UpdateTimeToLiveRequest
        {
            TableName = "orders",
            TimeToLiveSpecification = new TimeToLiveSpecification { AttributeName = "expires", Enabled = true }
        }, cancellationToken );
        await Client.PutItemAsync( "orders", new Dictionary<string, AttributeValue> { ["id"] = new( "1" ) }, cancellationToken );

        async Task UpdateAsync( UpdateTableRequest request )
        {
            request.TableName = "orders";
            await Client.UpdateTableAsync( request, cancellationToken );

            TableDescription table;
            do
            {
                await Task.Delay( 50, cancellationToken );
                table = ( await Client.DescribeTableAsync( "orders", cancellationToken ) ).Table;
            } while ( table.TableStatus != TableStatus.ACTIVE || ( table.GlobalSecondaryIndexes ?? [] ).Any( x => x.IndexStatus != IndexStatus.ACTIVE ) );
        }
    }
}

[Migration( 3000, null, null, true, DynamoDBFixture.Profile )]
public class DoNothing : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}

[Migration( 2000, null, null, true, DynamoDBFixture.Profile )]
public class RecreateOrders( IAmazonDynamoDB client ) : OrdersMigration( client )
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await Client.DeleteTableAsync( "orders", cancellationToken );
        await CreateAsync( "orders", "number" );
    }
}

[Migration( 1000, null, null, true, DynamoDBFixture.Profile )]
public class WarmIndex( IAmazonDynamoDB client ) : OrdersMigration( client )
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        CreateAsync( "orders", "id", request => request.GlobalSecondaryIndexes =
        [
            new GlobalSecondaryIndex
            {
                IndexName = "by_id",
                KeySchema = [new KeySchemaElement( "id", KeyType.HASH )],
                Projection = new Projection { ProjectionType = ProjectionType.ALL },
                WarmThroughput = new WarmThroughput { ReadUnitsPerSecond = 12000, WriteUnitsPerSecond = 4000 }
            }
        ] );
}

[Migration( 1000, null, null, true, DynamoDBFixture.Profile )]
public class CallsElsewhere : Migration
{
    public static Func<IAmazonDynamoDB> Client { get; set; }

    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        Client().ListTablesAsync( cancellationToken );
}

#endif
