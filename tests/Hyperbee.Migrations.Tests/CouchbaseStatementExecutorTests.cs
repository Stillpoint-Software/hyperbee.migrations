using Couchbase;
using Couchbase.Management.Buckets;
using Hyperbee.Migrations.Providers.Couchbase;
using Hyperbee.Migrations.Providers.Couchbase.Resources;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using NSubstitute;

namespace Hyperbee.Migrations.Tests;

[TestClass]
public class CouchbaseStatementExecutorTests
{
    [TestMethod]
    public async Task DropBucket_drops_a_bucket_that_exists_and_waits_until_it_is_gone()
    {
        var (cluster, buckets) = Cluster( "app" );
        var listed = new Queue<string[]>( [["app", "other"], ["app", "other"], ["other"]] );
        buckets.GetAllBucketsAsync( default ).ReturnsForAnyArgs( _ => Task.FromResult( Settings( listed.Dequeue() ) ) );

        await RunAsync( cluster, "DROP BUCKET `app`" );

        await buckets.Received( 1 ).DropBucketAsync( "app", Arg.Any<DropBucketOptions>() );
        Assert.IsEmpty( listed );
    }

    [TestMethod]
    public async Task DropBucket_skips_a_bucket_that_does_not_exist()
    {
        var (cluster, buckets) = Cluster( "other" );

        await RunAsync( cluster, "DROP BUCKET `app`" );

        await buckets.DidNotReceiveWithAnyArgs().DropBucketAsync( default, default );
    }

    [TestMethod]
    [DataRow( "app/_default", "app", "_default", "_default" )]
    [DataRow( "app/orders", "app", "_default", "orders" )]
    [DataRow( "app/sales/orders", "app", "sales", "orders" )]
    [DataRow( "app.sales.orders", "app", "sales", "orders" )]
    [DataRow( "app/ignored/sales/orders", "app", "sales", "orders" )]
    public void DocumentPath_names_the_bucket_scope_and_collection( string path, string bucket, string scope, string collection )
    {
        var (_, bucketName, scopeName, collectionName) = CouchbaseResourceRunner<Migration>.ParseDocumentPath( path );

        Assert.AreEqual( (bucket, scope, collection), (bucketName, scopeName, collectionName) );
    }

    [TestMethod]
    [DataRow( "app" )]
    [DataRow( "a/b/c/d/e" )]
    public void DocumentPath_with_too_few_or_too_many_parts_is_refused( string path ) =>
        Assert.ThrowsExactly<ArgumentException>( () => CouchbaseResourceRunner<Migration>.ParseDocumentPath( path ) );

    private static Task RunAsync( ICluster cluster, string script ) =>
        CouchbaseStatementExecutor.RunScriptAsync( cluster, Substitute.For<ICouchbaseRestApiService>(), script, CancellationToken.None );

    private static (ICluster, IBucketManager) Cluster( params string[] names )
    {
        var cluster = Substitute.For<ICluster>();
        var buckets = Substitute.For<IBucketManager>();
        cluster.Buckets.Returns( buckets );
        buckets.GetAllBucketsAsync( default ).ReturnsForAnyArgs( Settings( names ) );
        return (cluster, buckets);
    }

    private static Dictionary<string, BucketSettings> Settings( string[] names ) =>
        names.ToDictionary( x => x, x => new BucketSettings { Name = x } );
}
