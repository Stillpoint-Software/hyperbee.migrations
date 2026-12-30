using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Containers;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Tests.LongRun;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hyperbee.Migrations.Integration.Tests.WireCompatible;

#if INTEGRATIONS

// The Postgres provider against databases that speak its protocol. They differ from Postgres
// in one way that matters here: they do not roll DDL back. A failed migration therefore has
// to leave the Tier-1 sentinel (ADR-0027) and not the clean ledger that Tier 2 leaves.
//
// CI picks each provider's tests by name, so neither the namespace nor a class here may
// contain "Postgres": that job starts a container these tests do not use.
public abstract partial class WireCompatibleTests : LongRunTests
{
    private const string Profile = "wire-compatible";
    private readonly string _schema = $"s{Guid.NewGuid():N}";

    protected abstract NpgsqlDataSource DataSource { get; }

    [TestMethod]
    public async Task First_run_applies_every_migration_and_the_second_applies_none()
    {
        for ( var run = 1; run <= 2; run++ )
        {
            await RunAsync( typeof( CreatesATable ), typeof( InsertsARow ) );

            Assert.AreEqual( 1L, await ScalarAsync( $"SELECT COUNT(*) FROM {Table<CreatesATable>()}" ), $"run {run}" );
            Assert.AreEqual( 2L, await ScalarAsync( $"SELECT COUNT(*) FROM {_schema}.ledger" ), "two rows and no sentinel" );
            Assert.AreEqual( 0L, await ScalarAsync( $"SELECT COUNT(*) FROM {_schema}.ledger_lock" ) );
        }
    }

    [TestMethod]
    public async Task A_failed_migration_that_left_a_table_behind_stops_the_next_run()
    {
        var failure = await Assert.ThrowsAsync<Exception>( () => RunAsync( typeof( FailsAfterDdl ) ) );
        StringAssert.Contains( failure.ToString(), "failed on purpose" );
        Assert.AreEqual( 1L, await ScalarAsync( $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema = '{_schema}' AND table_name = 'fails_after_ddl'" ) );

        await Assert.ThrowsAsync<MigrationInterruptedException>( () => RunAsync( typeof( FailsAfterDdl ) ) );
    }

    [TestMethod]
    public async Task InitializeAsync_can_run_beside_itself_on_a_new_schema()
    {
        for ( var round = 0; round < 3; round++ )
        {
            await using var host = Host( $"{_schema}_{round}" );
            var store = host.GetRequiredService<IMigrationRecordStore>();

            await Task.WhenAll( Enumerable.Range( 0, 6 ).Select( _ => Task.Run( () => store.InitializeAsync() ) ) );
        }
    }

    // What an earlier version of the provider left on CockroachDB, where it failed halfway.
    [TestMethod]
    [DataRow( "" )]
    [DataRow( "CONSTRAINT ledger_kind_check CHECK (kind IN (0, 1, 2))" )]
    public async Task InitializeAsync_upgrades_a_ledger_without_the_current_constraint( string constraint )
    {
        await ExecuteAsync( $"CREATE SCHEMA {_schema}" );
        await ExecuteAsync( $"CREATE TABLE {_schema}.ledger (record_id varchar(255) PRIMARY KEY, run_on timestamp NOT NULL, kind smallint NOT NULL DEFAULT 0 {constraint})" );
        await using var host = Host( _schema );
        var store = host.GetRequiredService<IMigrationRecordStore>();

        await store.InitializeAsync();
        await store.WriteAsync( InProgressRecord.Build( "1" ) );

        var rejected = await Assert.ThrowsAsync<PostgresException>( () => ExecuteAsync( $"INSERT INTO {_schema}.ledger (record_id, run_on, kind) VALUES ('2', NOW(), 9)" ) );
        Assert.AreEqual( PostgresErrorCodes.CheckViolation, rejected.SqlState );
    }

    [TestMethod]
    public async Task Records_read_back_and_a_squash_covers_its_versions()
    {
        await using var host = Host( _schema );
        var store = host.GetRequiredService<IMigrationRecordStore>();
        await store.InitializeAsync();
        var record = new MigrationRecord { Id = "squash", Checksum = "abc", Kind = MigrationRecordKind.Squash, Replaces = [1, 2] };

        Assert.AreEqual( WriteOutcome.Created, await store.WriteAsync( record, WritePrecondition.MustNotExist ) );
        Assert.AreEqual( WriteOutcome.AlreadyExistsBenign, await store.WriteAsync( record, WritePrecondition.MustNotExist ) );

        CollectionAssert.AreEqual( new long[] { 1, 2 }, ( await store.ReadAsync( "squash" ) ).Replaces );
        CollectionAssert.AreEqual( new long[] { 2 }, ( await store.IntersectWithSquashedAsync( [2, 3] ) ).ToArray() );
        CollectionAssert.AreEqual( new[] { "squash" }, ( await store.IntersectWithAppliedAsync( ["squash", "other"] ) ).ToArray() );
    }

    [TestMethod]
    [DataRow( false, DisplayName = "free" )]
    [DataRow( true, DisplayName = "expired" )]
    public async Task A_lock_has_one_winner( bool expired )
    {
        await using var host = Host( _schema );
        var store = host.GetRequiredService<IMigrationRecordStore>();
        await store.InitializeAsync();

        for ( var round = 0; round < 5; round++ )
        {
            if ( expired )
                await ExecuteAsync( $"INSERT INTO {_schema}.ledger_lock VALUES (1, NOW() - INTERVAL '2 hours', NOW() - INTERVAL '1 hour')" );

            var locks = await Task.WhenAll( Enumerable.Range( 0, 8 ).Select( _ => Task.Run( () => TryLockAsync( store ) ) ) );

            Assert.AreEqual( 1, locks.Count( x => x != null ), $"round {round}" );
            Assert.IsNull( await TryLockAsync( store ), "the winner still holds it" );
            locks.Single( x => x != null ).Dispose();
        }
    }

    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( DataSource );
        services.AddPostgresMigrations( options =>
        {
            options.SchemaName = run;
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }

    private async Task RunAsync( params Type[] migrations )
    {
        await using var host = Host( _schema, migrations );
        await host.GetRequiredService<PostgresMigrationRunner>().RunAsync();
    }

    private ServiceProvider Host( string schema, params Type[] migrations )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
        services.AddSingleton( _ => new SchemaUnderTest( _schema ) );
        // A factory registration would hand the shared data source to the container to dispose.
        services.AddSingleton( DataSource );
        services.AddPostgresMigrations( options =>
        {
            options.SchemaName = schema;
            options.Profiles.Add( Profile );
            options.Assemblies.Add( new MigrationSet( migrations ) );
        } );
        return services.BuildServiceProvider();
    }

    private static async Task<IDisposable> TryLockAsync( IMigrationRecordStore store )
    {
        try
        {
            return await store.CreateLockAsync();
        }
        catch ( MigrationLockUnavailableException ex ) when ( ex.InnerException == null )
        {
            return null; // refused; a database error still fails the test
        }
    }

    private string Table<T>() => $"{_schema}.{TableName<T>()}";
    private static string TableName<T>() => typeof( T ) == typeof( CreatesATable ) ? "creates_a_table" : "fails_after_ddl";

    private async Task<object> ScalarAsync( string sql )
    {
        await using var command = DataSource.CreateCommand( sql );
        return await command.ExecuteScalarAsync();
    }

    private async Task ExecuteAsync( string sql )
    {
        await using var command = DataSource.CreateCommand( sql );
        await command.ExecuteNonQueryAsync();
    }

    // Limits discovery to the migrations a test names.
    private sealed class MigrationSet( Type[] types ) : System.Reflection.Assembly
    {
        public override Type[] GetTypes() => types;
    }

    public sealed record SchemaUnderTest( string Name );

    [Migration( 100, null, null, true, Profile )]
    public class CreatesATable( NpgsqlDataSource dataSource, SchemaUnderTest schema ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            await using var command = dataSource.CreateCommand( $"CREATE TABLE {schema.Name}.creates_a_table (id int PRIMARY KEY)" );
            await command.ExecuteNonQueryAsync( cancellationToken );
        }
    }

    [Migration( 200, null, null, true, Profile )]
    public class InsertsARow( NpgsqlDataSource dataSource, SchemaUnderTest schema ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            await using var command = dataSource.CreateCommand( $"INSERT INTO {schema.Name}.creates_a_table VALUES (1)" );
            await command.ExecuteNonQueryAsync( cancellationToken );
        }
    }

    // Uses the runner's transaction when there is one, as a resource script does.
    [Migration( 300, null, null, true, Profile )]
    public class FailsAfterDdl( NpgsqlDataSource dataSource, SchemaUnderTest schema ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            var ambient = MigrationContext.Current?.AmbientTransaction as PostgresMigrationTransaction;
            var sql = $"CREATE TABLE {schema.Name}.fails_after_ddl (id int PRIMARY KEY)";

            await using ( var command = ambient != null
                ? new NpgsqlCommand( sql, ambient.Connection, ambient.Transaction )
                : dataSource.CreateCommand( sql ) )
                await command.ExecuteNonQueryAsync( cancellationToken );

            throw new InvalidOperationException( "failed on purpose" );
        }
    }
}

[TestClass]
// Gating (ADR-0031): one single-node container, no image build.
[TestCategory( "Gating" )]
public class CockroachDbTests : WireCompatibleTests
{
    private static NpgsqlDataSource _dataSource;
    private static IContainer _container;
    private static string _connectionString;
    protected override NpgsqlDataSource DataSource => _dataSource;
    protected override IContainer Container => _container;
    protected override string ConnectionString => _connectionString;

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context )
    {
        _container = new ContainerBuilder( "cockroachdb/cockroach:v26.4.3" )
            .WithCommand( "start-single-node", "--insecure", "--store=type=mem,size=1GiB" )
            .WithPortBinding( 26257, assignRandomHostPort: true )
            .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer().UntilCommandIsCompleted( "./cockroach", "sql", "--insecure", "-e", "SELECT 1" ) )
            .WithCleanUp( true )
            .Build();
        await _container.StartAsync();
        _connectionString = $"Host={_container.Hostname};Port={_container.GetMappedPublicPort( 26257 )};Username=root;Database=defaultdb;SSL Mode=Disable";
        _dataSource = NpgsqlDataSource.Create( _connectionString );
    }
}

[TestClass]
// DDL in one YugabyteDB session can fail DDL in any other, whatever the schema.
[DoNotParallelize]
// Gating (ADR-0031): one single-node container, no image build.
[TestCategory( "Gating" )]
public class YugabyteDbTests : WireCompatibleTests
{
    private static NpgsqlDataSource _dataSource;
    private static IContainer _container;
    private static string _connectionString;
    protected override NpgsqlDataSource DataSource => _dataSource;
    protected override IContainer Container => _container;
    protected override string ConnectionString => _connectionString;

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context )
    {
        _container = new ContainerBuilder( "yugabytedb/yugabyte:2025.2.9.1-b3" )
            .WithCommand( "bin/yugabyted", "start", "--background=false" )
            .WithPortBinding( 5433, assignRandomHostPort: true )
            .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer().UntilCommandIsCompleted( "bash", "-c", "bin/ysqlsh -h $(hostname) -c 'SELECT 1'" ) )
            .WithCleanUp( true )
            .Build();
        await _container.StartAsync();
        _connectionString = $"Host={_container.Hostname};Port={_container.GetMappedPublicPort( 5433 )};Username=yugabyte;Password=yugabyte;Database=yugabyte";
        _dataSource = NpgsqlDataSource.Create( _connectionString );
    }
}

#endif
