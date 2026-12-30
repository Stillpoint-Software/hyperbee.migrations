using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Amazon.Runtime;
using Amazon.Runtime.Internal;

namespace Hyperbee.Migrations.Providers.DynamoDB.Squash;

// Watches every DynamoDB client that is created while a scratch database is being built,
// wherever the migration project creates it. It does two things:
//
// - It refuses any call that does not go to the scratch container. A project whose host
//   ignores the connection string it is given would otherwise run its migrations against
//   whatever account the default credentials belong to.
// - It keeps the table requests that succeeded. DynamoDB Local accepts settings such as
//   encryption and then forgets them, so the requests are the only place they can be read.
internal sealed class ScratchTraffic : IDisposable
{
    private static readonly AsyncLocal<ScratchTraffic> Current = new();
    private static readonly object Registration = new();

    private readonly Uri _endpoint;
    private readonly List<AmazonDynamoDBRequest> _requests = [];

    private ScratchTraffic( Uri endpoint ) => _endpoint = endpoint;

    public static ScratchTraffic Watch( string serviceUrl )
    {
        lock ( Registration )
        {
            // Does nothing when the name is already registered.
            RuntimePipelineCustomizerRegistry.Instance.Register( new Customizer() );
        }

        return Current.Value = new ScratchTraffic( new Uri( serviceUrl ) );
    }

    public IReadOnlyList<AmazonDynamoDBRequest> Requests
    {
        get
        {
            lock ( _requests )
                return _requests.ToArray();
        }
    }

    public void Dispose() => Current.Value = null;

    // Covers a client that the project created before the squash began, which is not watched.
    public void Check( IAmazonDynamoDB client ) => Check( client.Config.ServiceURL, "DynamoDB" );

    private void Check( string serviceUrl, string operation )
    {
        if ( serviceUrl == null || new Uri( serviceUrl ) != _endpoint )
            throw new InvalidOperationException(
                $"The migration project called {operation} on {serviceUrl ?? "AWS"}, not on the scratch database " +
                "it was given, so the call was not sent. Create its client from MigrationHostContext.ConnectionString, " +
                $"for example with {nameof( DynamoDBClientFactory )}.{nameof( DynamoDBClientFactory.Create )}." );
    }

    private void Keep( IExecutionContext context )
    {
        if ( context.RequestContext.OriginalRequest is CreateTableRequest or UpdateTableRequest or DeleteTableRequest )
        {
            lock ( _requests )
                _requests.Add( (AmazonDynamoDBRequest) context.RequestContext.OriginalRequest );
        }
    }

    private sealed class Customizer : IRuntimePipelineCustomizer
    {
        public string UniqueName => typeof( ScratchTraffic ).FullName;

        public void Customize( Type type, RuntimePipeline pipeline )
        {
            if ( Current.Value is { } traffic && typeof( AmazonDynamoDBClient ).IsAssignableFrom( type ) )
                pipeline.AddHandler( new Handler( traffic ) );
        }
    }

    private sealed class Handler( ScratchTraffic traffic ) : PipelineHandler
    {
        // The client has no synchronous table operations on any framework that this package targets.
        public override void InvokeSync( IExecutionContext executionContext )
        {
            Check( executionContext );
            base.InvokeSync( executionContext );
        }

        public override async Task<T> InvokeAsync<T>( IExecutionContext executionContext )
        {
            Check( executionContext );
            T response;

            try
            {
                response = await base.InvokeAsync<T>( executionContext ).ConfigureAwait( false );
            }
            catch ( AmazonDynamoDBException ex ) when ( IsAcceptedByAws( executionContext, ex ) )
            {
                response = (T) (object) new UpdateTableResponse { TableDescription = new TableDescription { TableStatus = TableStatus.ACTIVE } };
            }

            traffic.Keep( executionContext );
            return response;
        }

        // DynamoDB Local refuses an update that holds nothing but settings it does not know.
        private static bool IsAcceptedByAws( IExecutionContext context, AmazonDynamoDBException failure ) =>
            failure.Message == "Nothing to update"
            && context.RequestContext.OriginalRequest is UpdateTableRequest request
            && (request.SSESpecification != null || request.TableClass != null || request.WarmThroughput != null);

        private void Check( IExecutionContext context ) =>
            traffic.Check( context.RequestContext.ClientConfig.ServiceURL, context.RequestContext.RequestName );
    }
}
