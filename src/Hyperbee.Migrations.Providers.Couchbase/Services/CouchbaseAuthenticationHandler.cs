using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Couchbase;
using Couchbase.Core.IO.Authentication.Authenticators;
using Microsoft.Extensions.Options;

namespace Hyperbee.Migrations.Providers.Couchbase.Services
{
    internal class CouchbaseAuthenticationHandler : DelegatingHandler
    {
        private readonly IAuthenticator _authenticator;

        public CouchbaseAuthenticationHandler( IOptions<ClusterOptions> options )
        {
            _authenticator = options.Value.Authenticator ?? LegacyPasswordAuthenticator( options.Value );
        }

        // Hosts configured before CouchbaseNetClient 3.10 set the deprecated UserName /
        // Password properties and leave Authenticator null. Honor them so those hosts
        // keep working; WithPasswordAuthentication hosts take the branch above.
#pragma warning disable CS0618
        private static PasswordAuthenticator LegacyPasswordAuthenticator( ClusterOptions options ) =>
            new( options.UserName, options.Password );
#pragma warning restore CS0618

        protected override Task<HttpResponseMessage> SendAsync( HttpRequestMessage request, CancellationToken cancellationToken )
        {
            _authenticator.AuthenticateHttpRequest( request );
            return base.SendAsync( request, cancellationToken );
        }
    }
}
