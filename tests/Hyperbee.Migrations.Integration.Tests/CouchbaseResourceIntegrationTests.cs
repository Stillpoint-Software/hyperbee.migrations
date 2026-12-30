//#define INTEGRATIONS
using System.Net.Http.Headers;
using System.Text;
using Couchbase;
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations.Integration.Tests.Container.Couchbase;
using Hyperbee.Migrations.Providers.Couchbase.Resources;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Testcontainers.Couchbase;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Statements and seed documents against a real Couchbase, checked by what the cluster holds afterwards.
[TestClass]
[DoNotParallelize]
// LocalOnly: heavy container-based integration test; excluded from the gating CI matrix (does not gate the NuGet publish). Runs locally / on demand.
[TestCategory( "LocalOnly" )]
public class CouchbaseResourceIntegrationTests
{
    private static IsolatedCouchbaseContainer _container;
    private static HttpClient _http;
    private static CouchbaseRestApiService _restApi;

    [ClassInitialize( InheritanceBehavior.None )]
    public static async Task ClassSetup( TestContext context )
    {
        _container = await IsolatedCouchbaseContainer.StartAsync( CancellationToken.None );

        _http = new HttpClient();
        _http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue( "Basic", Convert.ToBase64String(
            Encoding.ASCII.GetBytes( $"{CouchbaseBuilder.DefaultUsername}:{CouchbaseBuilder.DefaultPassword}" ) ) );

        _restApi = new CouchbaseRestApiService(
            _http,
            new OptionsWrapper<ClusterOptions>( new ClusterOptions
            {
                ConnectionString = _container.ConnectionString,
                BootstrapHttpPort = _container.MgmtPort
            } ),
            NullLogger<CouchbaseRestApiService>.Instance );
    }

    [ClassCleanup( InheritanceBehavior.None )]
    public static async Task ClassCleanup()
    {
        _http?.Dispose();

        if ( _container != null )
            await _container.DisposeAsync();
    }

    [TestMethod]
    public async Task DropBucket_deletes_the_bucket_and_can_run_again()
    {
        await RunAsync( "CREATE BUCKET `doomed` TYPE COUCHBASE RAMQUOTA 100;" );
        Assert.IsTrue( await BucketExistsAsync( "doomed" ) );

        await RunAsync( "DROP BUCKET `doomed`;" );
        Assert.IsFalse( await BucketExistsAsync( "doomed" ) );

        await RunAsync( "DROP BUCKET `doomed`;" );
    }

    [TestMethod]
    public async Task DropBucket_then_CreateBucket_leaves_a_new_bucket()
    {
        await RunAsync( """
            CREATE BUCKET `again` TYPE COUCHBASE RAMQUOTA 100;
            CREATE SCOPE `again`.`old`;
            """ );

        await RunAsync( """
            DROP BUCKET `again`;
            CREATE BUCKET `again` TYPE COUCHBASE RAMQUOTA 100;
            CREATE SCOPE `again`.`new`;
            """ );

        var bucket = await _container.ClusterHandle.BucketAsync( "again" );
        var scopes = (await bucket.Collections.GetAllScopesAsync()).Select( x => x.Name ).ToArray();

        CollectionAssert.Contains( scopes, "new" );
        CollectionAssert.DoesNotContain( scopes, "old" );
    }

    [TestMethod]
    public async Task DocumentsFrom_writes_to_the_scope_and_collection_in_the_path()
    {
        // The default scope has a collection with the same name, so a wrong scope does not fail by itself.
        await RunAsync( """
            CREATE BUCKET `seed` TYPE COUCHBASE RAMQUOTA 100;
            CREATE COLLECTION `seed`.`_default`.`orders`;
            CREATE SCOPE `seed`.`sales`;
            CREATE COLLECTION `seed`.`sales`.`orders`;
            """ );

        var runner = new CouchbaseResourceRunner<CouchbaseSeedMigration>(
            new FixedClusterProvider( _container.ClusterHandle ), _restApi, NullLogger<CouchbaseSeedMigration>.Instance );

        await runner.DocumentsFromAsync( ["seed/sales/orders", "seed/_default"] );

        Assert.IsTrue( await DocumentExistsAsync( "sales", "orders", "order::1" ) );
        Assert.IsFalse( await DocumentExistsAsync( "_default", "orders", "order::1" ) );
        Assert.IsTrue( await DocumentExistsAsync( "_default", "_default", "user::1" ) );
    }

    // helpers

    private static Task RunAsync( string script ) =>
        CouchbaseStatementExecutor.RunScriptAsync( _container.ClusterHandle, _restApi, script, CancellationToken.None );

    // Asks the server, and not the provider's own check.
    private static async Task<bool> BucketExistsAsync( string name )
    {
        using var response = await _http.GetAsync( $"http://localhost:{_container.MgmtPort}/pools/default/buckets/{name}" );
        return response.IsSuccessStatusCode;
    }

    private static async Task<bool> DocumentExistsAsync( string scope, string collection, string id )
    {
        var bucket = await _container.ClusterHandle.BucketAsync( "seed" );
        return (await bucket.Scope( scope ).Collection( collection ).ExistsAsync( id )).Exists;
    }

    private sealed class FixedClusterProvider( ICluster cluster ) : IClusterProvider
    {
        public ValueTask<ICluster> GetClusterAsync() => new( cluster );

        public ValueTask DisposeAsync() => default;

        // The container owns the cluster.
        public void Dispose() { }
    }
}

// Names the embedded documents. The profile keeps it out of the tests that run every migration here.
[Migration( 9301, null, null, true, "couchbase-seed-fixture" )]
public class CouchbaseSeedMigration : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}

#endif
