//#define INTEGRATIONS
using System.Reflection;
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations.Integration.Tests.Container.Aerospike;
using Hyperbee.Migrations.Integration.Tests.Container.Couchbase;
using Hyperbee.Migrations.Integration.Tests.Container.MongoDb;
using Hyperbee.Migrations.Integration.Tests.Container.OpenSearch;
using Hyperbee.Migrations.Integration.Tests.Container.Postgres;
using Hyperbee.Migrations.Providers.Aerospike;
using Hyperbee.Migrations.Providers.Couchbase;
using Hyperbee.Migrations.Providers.MongoDB;
using Hyperbee.Migrations.Providers.OpenSearch;
using Hyperbee.Migrations.Providers.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// The last step of a squash is to delete the migrations it replaces. After that, only the ledger
// can say whether a database has them. These run the provider's own runner and ledger with an
// assembly that holds the squash alone. One class for each provider, because CI selects by name.

[TestClass]
[TestCategory( "Gating" )]
public class PostgresDeletedOriginalsTests
{
    [TestMethod]
    public Task Runner_DecidesFromTheLedger() => DeletedOriginals.VerifyAsync<PostgresMigrationRunner>( ( services, name, configure ) =>
    {
        services.AddSingleton( NpgsqlDataSource.Create( new NpgsqlConnectionStringBuilder( PostgresTestContainer.Connection.ConnectionString ) { Password = "test" } ) );
        services.AddPostgresMigrations( opts =>
        {
            opts.SchemaName = name;
            configure( opts );
        } );
    } );
}

[TestClass]
[TestCategory( "Gating" )]
public class MongoDBDeletedOriginalsTests
{
    [TestMethod]
    public Task Runner_DecidesFromTheLedger() => DeletedOriginals.VerifyAsync<MongoDBMigrationRunner>( ( services, name, configure ) =>
    {
        services.AddSingleton( MongoDbTestContainer.Client );
        services.AddMongoDBMigrations( opts =>
        {
            opts.DatabaseName = name;
            configure( opts );
        } );
    } );
}

[TestClass]
[TestCategory( "Gating" )]
public class OpenSearchDeletedOriginalsTests
{
    [TestMethod]
    public Task Runner_DecidesFromTheLedger() => DeletedOriginals.VerifyAsync<OpenSearchMigrationRunner>( ( services, name, configure ) =>
    {
        services.AddSingleton( OpenSearchTestContainer.Client );
        services.AddOpenSearchMigrations( opts =>
        {
            opts.LedgerIndex = $".{name}-ledger";
            opts.LockIndex = $".{name}-lock";
            configure( opts );
        } );
    } );
}

[TestClass]
[TestCategory( "Gating" )]
public class AerospikeDeletedOriginalsTests
{
    [TestMethod]
    public Task Runner_DecidesFromTheLedger() => DeletedOriginals.VerifyAsync<AerospikeMigrationRunner>( ( services, name, configure ) =>
    {
        services.AddSingleton( AerospikeTestContainer.AsyncClient );
        services.AddSingleton( AerospikeTestContainer.Client );
        services.AddAerospikeMigrations( opts =>
        {
            opts.MigrationSet = name;
            opts.LockName = name;
            configure( opts );
        } );
    } );
}

[TestClass]
[TestCategory( "LocalOnly" )] // starts its own Couchbase
public class CouchbaseDeletedOriginalsTests
{
    [TestMethod]
    public async Task Runner_DecidesFromTheLedger()
    {
        await using var container = await IsolatedCouchbaseContainer.StartAsync();

        await DeletedOriginals.VerifyAsync<CouchbaseMigrationRunner>( ( services, name, configure ) =>
        {
            services.AddCouchbase( opts =>
            {
                opts.ConnectionString = container.ConnectionString;
                opts.BootstrapHttpPort = container.MgmtPort;
                opts.WithPasswordAuthentication( "Administrator", "password" );
            } );
            services.AddCouchbaseMigrations( opts =>
            {
                opts.BucketName = container.BucketName;
                opts.ScopeName = name;
                opts.CollectionName = "ledger";
                opts.LockName = name;
                configure( opts );
            } );
        } );
    }
}

internal static class DeletedOriginals
{
    // Other tests discover every migration in this assembly that has no profile.
    private const string Profile = "deleted-originals";

    public delegate void Register( IServiceCollection services, string ledgerName, Action<MigrationOptions> configure );

    public static async Task VerifyAsync<TRunner>( Register register ) where TRunner : MigrationRunner
    {
        // a new database runs the squash, and only once
        var body = await RunAsync();
        Assert.AreEqual( 1, body.Runs );

        // a database that has every original records the squash and does not run it
        body = await RunAsync( "record.1000.create-users", "record.2000.create-orders" );
        Assert.AreEqual( 0, body.Runs );

        // one that has some of them is refused; the in-flight row is a migration that never finished
        var refused = await Assert.ThrowsExactlyAsync<MidRangeSquashException>(
            () => RunAsync( "record.1000.create-users", InProgressRecord.IdFor( "record.2000.create-orders" ) ) );
        CollectionAssert.AreEqual( new[] { 2000L }, refused.MissingVersions.ToArray() );

        async Task<SquashBody> RunAsync( params string[] ledger )
        {
            var name = "deleted_" + Guid.NewGuid().ToString( "n" )[..12];
            var body = new SquashBody();

            var services = new ServiceCollection();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddLogging();
            services.AddSingleton( body );
            register( services, name, opts =>
            {
                opts.Assemblies = [new SquashAlone()];
                opts.Profiles.Add( Profile );
            } );
            await using var provider = services.BuildServiceProvider();

            var store = provider.GetRequiredService<IMigrationRecordStore>();
            await store.InitializeAsync();
            foreach ( var id in ledger )
                await store.WriteAsync( id );

            CollectionAssert.IsSubsetOf( ledger, ( await store.ReadRecordIdsAsync() ).ToArray() );

            await provider.GetRequiredService<TRunner>().RunAsync();
            await provider.GetRequiredService<TRunner>().RunAsync();

            var squash = await store.ReadAsync( "record.2001.squash-2001" );
            Assert.AreEqual( MigrationRecordKind.Squash, squash.Kind );
            CollectionAssert.AreEqual( new[] { 1000L, 2000L }, squash.Replaces );
            return body;
        }
    }

    private sealed class SquashAlone : Assembly
    {
        public override Type[] GetTypes() => [typeof( Squash_2001 )];
    }

    public sealed class SquashBody
    {
        public int Runs { get; set; }
    }

    [Migration( 2001, null, null, true, Profile, Replaces = [1000, 2000] )]
    public class Squash_2001( SquashBody body ) : Migration
    {
        public override Task UpAsync( CancellationToken cancellationToken = default )
        {
            body.Runs++;
            return Task.CompletedTask;
        }
    }
}

#endif
