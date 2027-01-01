using System.Net;
using Couchbase;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests;

[TestClass]
public class CouchbaseRestApiServiceTests
{
    // A bucket has an empty node list for the first seconds after its creation. The query service
    // cannot use the bucket yet, so CREATE PRIMARY INDEX fails with 12003 "empty vBucketMap".
    [TestMethod]
    [DataRow( "", false )]
    [DataRow( """{ "clusterMembership": "inactiveAdded", "status": "healthy" }""", false )]
    [DataRow( """{ "clusterMembership": "active", "status": "warmup" }""", false )]
    [DataRow( """{ "clusterMembership": "active", "status": "healthy" }, { "clusterMembership": "active", "status": "warmup" }""", false )]
    [DataRow( """{ "clusterMembership": "active", "status": "healthy" }""", true )]
    public async Task A_bucket_is_healthy_when_it_has_active_nodes_and_all_are_healthy( string nodes, bool expected )
    {
        using var http = new HttpClient( new Answer( $$"""{ "nodes": [{{nodes}}] }""" ) );
        var service = new CouchbaseRestApiService(
            http,
            Options.Create( new ClusterOptions { ConnectionString = "couchbase://localhost" } ),
            NullLogger<CouchbaseRestApiService>.Instance );

        Assert.AreEqual( expected, await service.BucketHealthyAsync( "ledger" ) );
    }

    private sealed class Answer( string json ) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync( HttpRequestMessage request, CancellationToken cancellationToken ) =>
            Task.FromResult( new HttpResponseMessage( HttpStatusCode.OK ) { Content = new StringContent( json ) } );
    }
}
