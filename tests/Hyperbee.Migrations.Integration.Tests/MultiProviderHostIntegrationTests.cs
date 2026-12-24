//#define INTEGRATIONS
using Hyperbee.Migrations.Integration.Tests.Container.MongoDb;
using Hyperbee.Migrations.Integration.Tests.Container.Postgres;
using Hyperbee.Migrations.Providers.MongoDB;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Providers.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Multi-runner Phase 2 Task 2.1 (R-P9): live two-provider integration.
//
// Spins both Postgres + MongoDB containers, registers both providers on a
// single IServiceCollection, resolves each typed runner, and runs each.
// The unit-tier MultiProviderHostTests cover DI shape; this suite proves
// the runners actually execute end-to-end against live clusters without
// interfering (independent ledgers, independent locks, independent
// discovery scopes).
//
// Per ADR-0023: base MigrationRunner resolution in a multi-provider host
// throws; operators MUST resolve the typed runner.

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): shared assembly-fixture container, no Docker image build,
// not multi-node. Runs on every PR.
[TestCategory( "Gating" )]
public class MultiProviderHostIntegrationTests
{
    [TestInitialize]
    public void Setup()
    {
        Assert.IsNotNull( PostgresTestContainer.Connection,
            "PostgresTestContainer must initialize before this test class runs." );
        Assert.IsNotNull( MongoDbTestContainer.Client,
            "MongoDbTestContainer must initialize before this test class runs." );
    }

    [TestMethod]
    public async Task TwoProviders_BothRunnersExecuteIndependently()
    {
        // Build a service collection that hosts BOTH providers. Configure
        // each with empty Profiles so reflection-based migration discovery
        // returns nothing (the test goal is the bootstrap + ledger paths
        // executing cleanly, not the actual application of migrations).
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        // AddLogging wires both ILoggerFactory + the open-generic ILogger<T>
        // services that PostgresRecordStore etc. require at construction.
        services.AddLogging();

        // Postgres dependency: NpgsqlDataSource from the live container.
        var pgConnString = ((Npgsql.NpgsqlConnection) PostgresTestContainer.Connection).ConnectionString;
        services.AddSingleton( new Npgsql.NpgsqlDataSourceBuilder( pgConnString ).Build() );

        // MongoDB dependency: client from the live container.
        services.AddSingleton( MongoDbTestContainer.Client );

        services.AddPostgresMigrations( opts =>
        {
            opts.SchemaName = "multi_pg";
            opts.Profiles = new[] { "two-runner-test-pg" };
            opts.Assemblies = new List<System.Reflection.Assembly> { typeof( MultiProviderHostIntegrationTests ).Assembly };
        } );
        services.AddMongoDBMigrations( opts =>
        {
            opts.DatabaseName = "multi_mongo";
            opts.Profiles = new[] { "two-runner-test-mongo" };
            opts.Assemblies = new List<System.Reflection.Assembly> { typeof( MultiProviderHostIntegrationTests ).Assembly };
        } );

        await using var sp = services.BuildServiceProvider();

        // Both typed runners must resolve.
        var pgRunner = sp.GetRequiredService<PostgresMigrationRunner>();
        var moRunner = sp.GetRequiredService<MongoDBMigrationRunner>();
        Assert.IsNotNull( pgRunner );
        Assert.IsNotNull( moRunner );
        Assert.AreNotSame( (object) pgRunner, (object) moRunner );

        // Base resolution MUST throw in the multi-provider host (ADR-0023 F1).
        var thrown = Assert.ThrowsExactly<InvalidOperationException>(
            () => sp.GetRequiredService<MigrationRunner>() );
        StringAssert.Contains( thrown.Message, "Postgres" );
        StringAssert.Contains( thrown.Message, "MongoDB" );

        // Both runners execute to completion against their own clusters.
        // The Postgres runner creates its schema + ledger + lock tables
        // against the Postgres container; the MongoDB runner creates its
        // ledger collection against the MongoDB container. Neither sees
        // the other's records.
        await pgRunner.RunAsync();
        await moRunner.RunAsync();

        // Defense-in-depth: re-running each is a no-op (both ledgers
        // already initialized; no migrations to apply).
        await pgRunner.RunAsync();
        await moRunner.RunAsync();
    }

    [TestMethod]
    public async Task TwoProviders_ParallelComposition_BothComplete()
    {
        // Per the multi-provider-hosts.md operator guide: when providers
        // are disjoint (no cross-store invariants), `Task.WhenAll` is the
        // valid parallel-composition pattern (provider locks are
        // independent per ADR-0005).
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        // AddLogging wires both ILoggerFactory + the open-generic ILogger<T>
        // services that PostgresRecordStore etc. require at construction.
        services.AddLogging();

        var pgConnString = ((Npgsql.NpgsqlConnection) PostgresTestContainer.Connection).ConnectionString;
        services.AddSingleton( new Npgsql.NpgsqlDataSourceBuilder( pgConnString ).Build() );
        services.AddSingleton( MongoDbTestContainer.Client );

        services.AddPostgresMigrations( opts =>
        {
            opts.SchemaName = "multi_pg_parallel";
            opts.Profiles = new[] { "parallel-test-pg" };
            opts.Assemblies = new List<System.Reflection.Assembly> { typeof( MultiProviderHostIntegrationTests ).Assembly };
        } );
        services.AddMongoDBMigrations( opts =>
        {
            opts.DatabaseName = "multi_mongo_parallel";
            opts.Profiles = new[] { "parallel-test-mongo" };
            opts.Assemblies = new List<System.Reflection.Assembly> { typeof( MultiProviderHostIntegrationTests ).Assembly };
        } );

        await using var sp = services.BuildServiceProvider();
        var pgRunner = sp.GetRequiredService<PostgresMigrationRunner>();
        var moRunner = sp.GetRequiredService<MongoDBMigrationRunner>();

        // Parallel execution -- max of both bootstrap costs, not sum.
        await Task.WhenAll( pgRunner.RunAsync(), moRunner.RunAsync() );
    }

    // Limits discovery to the named migrations. This assembly holds other fixtures that
    // carry no profile, and those run in every host that scans it.
    private sealed class MigrationSet( params Type[] types ) : System.Reflection.Assembly
    {
        public override Type[] GetTypes() => types;
    }

    // SQLite needs no container, but pairing it with one that does proves the point of
    // a multi-provider host: each ledger holds only its own provider's migrations.
    // CI picks each provider's tests by name, so this one must not name a server provider.
    [TestMethod]
    public async Task SqliteBesideAServer_KeepsAnIndependentLedger()
    {
        var databasePath = Path.Combine( Path.GetTempPath(), $"hyperbee-multi-{Guid.NewGuid():N}.db" );
        var schema = $"multi_{Guid.NewGuid():N}";
        var pgConnString = ((Npgsql.NpgsqlConnection) PostgresTestContainer.Connection).ConnectionString;

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
        services.AddSingleton( _ => new Npgsql.NpgsqlDataSourceBuilder( pgConnString ).Build() );
        services.AddSqliteConnection( $"Data Source={databasePath};Pooling=False" );

        services.AddPostgresMigrations( opts =>
        {
            opts.SchemaName = schema;
            opts.Profiles = ["postgres-beside-sqlite"];
            opts.Assemblies = [new MigrationSet( typeof( BesideSqlite ) )];
        } );
        services.AddSqliteMigrations( opts =>
        {
            opts.Profiles = ["sqlite-beside-postgres"];
            opts.Assemblies = [new MigrationSet( typeof( BesidePostgres ) )];
        } );

        await using var sp = services.BuildServiceProvider();

        try
        {
            var thrown = Assert.ThrowsExactly<InvalidOperationException>( () => sp.GetRequiredService<MigrationRunner>() );
            StringAssert.Contains( thrown.Message, "Sqlite" );

            await sp.GetRequiredService<PostgresMigrationRunner>().RunAsync();
            await sp.GetRequiredService<SqliteMigrationRunner>().RunAsync();

            CollectionAssert.AreEqual( new[] { "record.9001.besidesqlite" }, await PostgresLedgerAsync() );
            CollectionAssert.AreEqual( new[] { "record.9002.besidepostgres" }, await SqliteLedgerAsync() );
        }
        finally
        {
            await using var drop = sp.GetRequiredService<Npgsql.NpgsqlDataSource>()
                .CreateCommand( $"DROP SCHEMA IF EXISTS {schema} CASCADE" );
            await drop.ExecuteNonQueryAsync();
            File.Delete( databasePath );
        }

        return;

        async Task<string[]> PostgresLedgerAsync()
        {
            await using var command = sp.GetRequiredService<Npgsql.NpgsqlDataSource>()
                .CreateCommand( $"SELECT record_id FROM {schema}.ledger" );
            return await ReadAsync( command );
        }

        async Task<string[]> SqliteLedgerAsync()
        {
            await using var connection = await sp.GetRequiredService<SqliteConnectionFactory>().OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT record_id FROM migration_ledger";
            return await ReadAsync( command );
        }

        static async Task<string[]> ReadAsync( System.Data.Common.DbCommand command )
        {
            var ids = new List<string>();
            await using var reader = await command.ExecuteReaderAsync();
            while ( await reader.ReadAsync() )
                ids.Add( reader.GetString( 0 ) );
            return ids.ToArray();
        }
    }
}

[Migration( 9001, null, null, true, "postgres-beside-sqlite" )]
public class BesideSqlite : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}

[Migration( 9002, null, null, true, "sqlite-beside-postgres" )]
public class BesidePostgres : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}

#endif
