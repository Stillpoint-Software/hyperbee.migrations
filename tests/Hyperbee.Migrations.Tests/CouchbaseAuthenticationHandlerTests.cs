#nullable enable
using System.Net;
using System.Net.Http;
using System.Text;
using Couchbase;
using FluentAssertions;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Microsoft.Extensions.Options;

namespace Hyperbee.Migrations.Tests;

// The REST handler must send Basic credentials whichever way the consumer
// configured ClusterOptions: the current WithPasswordAuthentication API, or the
// deprecated UserName / Password properties that existing hosts still set.

[TestClass]
public class CouchbaseAuthenticationHandlerTests
{
    private static readonly string ExpectedParameter =
        Convert.ToBase64String( Encoding.UTF8.GetBytes( "Administrator:secret" ) );

    [TestMethod]
    public async Task Sends_basic_credentials_from_password_authenticator()
    {
        var options = new ClusterOptions().WithPasswordAuthentication( "Administrator", "secret" );

        var header = await SendAndCaptureAuthorizationAsync( options );

        header.Should().NotBeNull();
        header!.Scheme.Should().Be( "Basic" );
        header.Parameter.Should().Be( ExpectedParameter );
    }

    [TestMethod]
    public async Task Sends_basic_credentials_from_legacy_username_and_password()
    {
#pragma warning disable CS0618 // exercising the deprecated configuration path on purpose
        var options = new ClusterOptions { UserName = "Administrator", Password = "secret" };
#pragma warning restore CS0618

        var header = await SendAndCaptureAuthorizationAsync( options );

        header.Should().NotBeNull();
        header!.Scheme.Should().Be( "Basic" );
        header.Parameter.Should().Be( ExpectedParameter );
    }

    private static async Task<System.Net.Http.Headers.AuthenticationHeaderValue?> SendAndCaptureAuthorizationAsync( ClusterOptions options )
    {
        var capture = new CaptureHandler();
        var handler = new CouchbaseAuthenticationHandler( Options.Create( options ) ) { InnerHandler = capture };

        using var invoker = new HttpMessageInvoker( handler );
        using var request = new HttpRequestMessage( HttpMethod.Get, "http://localhost:8091/pools" );
        using var response = await invoker.SendAsync( request, CancellationToken.None );

        return capture.Authorization;
    }

    private sealed class CaptureHandler : HttpMessageHandler
    {
        public System.Net.Http.Headers.AuthenticationHeaderValue? Authorization { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync( HttpRequestMessage request, CancellationToken cancellationToken )
        {
            Authorization = request.Headers.Authorization;
            return Task.FromResult( new HttpResponseMessage( HttpStatusCode.OK ) );
        }
    }
}
