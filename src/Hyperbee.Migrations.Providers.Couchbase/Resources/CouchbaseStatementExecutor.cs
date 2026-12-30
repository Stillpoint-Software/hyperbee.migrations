using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Couchbase;
using Couchbase.Core.Exceptions;
using Couchbase.Management.Buckets;
using Hyperbee.Migrations.Providers.Couchbase.Parsers;
using Hyperbee.Migrations.Providers.Couchbase.Services;
using Hyperbee.Migrations.Wait;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.Couchbase.Resources;

// Runs parsed statements. The squash command uses it too, so that it checks a generated file with
// the code that will run it.
internal sealed class CouchbaseStatementExecutor
{
    private const string DefaultName = "_default";
    private static readonly TimeSpan VisibleTimeout = TimeSpan.FromMinutes( 1 );

    private readonly ClusterHelper _clusterHelper;
    private readonly ICouchbaseRestApiService _restApiService;
    private readonly ILogger _logger;

    public CouchbaseStatementExecutor( ClusterHelper clusterHelper, ICouchbaseRestApiService restApiService, ILogger logger )
    {
        _clusterHelper = clusterHelper;
        _restApiService = restApiService;
        _logger = logger;
    }

    public static async Task RunScriptAsync( ICluster cluster, ICouchbaseRestApiService restApiService, string script, CancellationToken cancellationToken )
    {
        var executor = new CouchbaseStatementExecutor( cluster.Helper(), restApiService, logger: null );
        foreach ( var statement in new StatementParser().ParseScript( script ) )
            await executor.ExecuteAsync( statement, cancellationToken ).ConfigureAwait( false );
    }

    public async Task ExecuteAsync( StatementItem statementItem, CancellationToken cancellationToken )
    {
        switch ( statementItem.StatementType )
        {
            case StatementType.CreateBucket:
                await CreateBucketAsync( statementItem, cancellationToken ).ConfigureAwait( false );
                break;

            case StatementType.CreateScope:
                await CreateScopeAsync( statementItem, cancellationToken ).ConfigureAwait( false );
                break;

            case StatementType.CreateCollection:
                await CreateCollectionAsync( statementItem, cancellationToken ).ConfigureAwait( false );
                break;

            case StatementType.DropBucket:
                await DropBucketAsync( statementItem, cancellationToken ).ConfigureAwait( false );
                break;

            case StatementType.DropScope:
                await DropScopeAsync( statementItem ).ConfigureAwait( false );
                break;

            case StatementType.DropCollection:
                await DropCollectionAsync( statementItem ).ConfigureAwait( false );
                break;

            case StatementType.CreateIndex:
            case StatementType.CreatePrimaryIndex:
                await CreateIndexAsync( statementItem, cancellationToken ).ConfigureAwait( false );
                break;

            case StatementType.Update:
                await UpdateStatementAsync( statementItem ).ConfigureAwait( false );
                break;

            case StatementType.Build:
                await BuildIndexesAsync( statementItem, cancellationToken ).ConfigureAwait( false );
                break;

            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private async Task CreateBucketAsync( StatementItem item, CancellationToken operationCancellationToken = default )
    {
        await CreateBucketAndWaitForReadyAsync( item.BucketSettings, operationCancellationToken );
    }

    private async Task DropBucketAsync( StatementItem item, CancellationToken cancellationToken )
    {
        if ( !await _clusterHelper.BucketExistsAsync( item.Keyspace.BucketName ).ConfigureAwait( false ) )
            return;

        _logger?.LogInformation( "DROP BUCKET {keyspace}", item.Keyspace );
        await _clusterHelper.Cluster.Buckets.DropBucketAsync( item.Keyspace.BucketName ).ConfigureAwait( false );

        // A CREATE BUCKET with the same name can follow, and it skips a bucket that is still listed.
        await WaitHelper.WaitUntilAsync(
            async _ => !await _clusterHelper.BucketExistsAsync( item.Keyspace.BucketName ).ConfigureAwait( false ),
            new PauseRetryStrategy(),
            cancellationToken
        ).ConfigureAwait( false );
    }

    private async Task CreateScopeAsync( StatementItem item, CancellationToken cancellationToken )
    {
        // A scope reference has two parts, and the parser calls the second one the collection.
        var (_, bucketName, _, scopeName) = item.Keyspace;

        // The same rule as CREATE BUCKET and CREATE INDEX (ADR-0027): a migration that was
        // interrupted runs again.
        if ( scopeName != null && await _clusterHelper.ScopeExistsAsync( bucketName, scopeName ).ConfigureAwait( false ) )
        {
            _logger?.LogInformation( "CREATE SCOPE {keyspace} skipped (already exists)", item.Keyspace );
            return;
        }

        _logger?.LogInformation( "CREATE SCOPE {keyspace}", item.Keyspace );
        await WhenVisibleAsync(
            () => _clusterHelper.QueryExecuteAsync( item.Statement ),
            () => _clusterHelper.BucketExistsAsync( bucketName ),
            cancellationToken ).ConfigureAwait( false );
    }

    private async Task DropScopeAsync( StatementItem item )
    {
        _logger?.LogInformation( "DROP SCOPE {keyspace}", item.Keyspace );
        await _clusterHelper.QueryExecuteAsync( item.Statement ).ConfigureAwait( false );
    }

    private async Task CreateCollectionAsync( StatementItem item, CancellationToken cancellationToken )
    {
        var (_, bucketName, scopeName, collectionName) = item.Keyspace;
        scopeName ??= DefaultName;

        if ( collectionName != null && await _clusterHelper.CollectionExistsAsync( bucketName, scopeName, collectionName ).ConfigureAwait( false ) )
        {
            _logger?.LogInformation( "CREATE COLLECTION {keyspace} skipped (already exists)", item.Keyspace );
            return;
        }

        _logger?.LogInformation( "CREATE COLLECTION {keyspace}", item.Keyspace );
        await WhenVisibleAsync(
            () => _clusterHelper.QueryExecuteAsync( item.Statement ),
            () => _clusterHelper.ScopeExistsAsync( bucketName, scopeName ),
            cancellationToken ).ConfigureAwait( false );
    }

    private async Task DropCollectionAsync( StatementItem item )
    {
        _logger?.LogInformation( "DROP COLLECTION {keyspace}", item.Keyspace );
        await _clusterHelper.QueryExecuteAsync( item.Statement ).ConfigureAwait( false );
    }

    private async Task BuildIndexesAsync( StatementItem item, CancellationToken cancellationToken )
    {
        _logger?.LogInformation( "BUILD INDEX ON {keyspace}", item.Keyspace );

        await ExecuteIndexStatementAsync( item, cancellationToken ).ConfigureAwait( false );
    }

    // The index service builds one batch for a collection at a time. While it does, it answers the
    // next statement with an error, although it has taken the statement and goes on by itself:
    // "Some index will be retried building in the background", "Index ... will retry building in the
    // background", "Index creation will be retried in background".
    private async Task ExecuteIndexStatementAsync( StatementItem item, CancellationToken cancellationToken )
    {
        try
        {
            await WhenVisibleAsync(
                () => _clusterHelper.QueryExecuteAsync( item.Statement ),
                () => KeyspaceExistsAsync( item.Keyspace ),
                cancellationToken ).ConfigureAwait( false );
        }
        catch ( InternalServerFailureException ex ) when ( IsRetriedByTheServer( ex.Message ) )
        {
            _logger?.LogInformation( "The index service finishes {statementType} on {keyspace} in the background.", item.StatementType, item.Keyspace );
        }
    }

    internal static bool IsRetriedByTheServer( string message ) =>
        message != null
        && (message.Contains( "in the background", StringComparison.OrdinalIgnoreCase )
            || message.Contains( "retried in background", StringComparison.OrdinalIgnoreCase ));

    private async Task CreateIndexAsync( StatementItem item, CancellationToken cancellationToken )
    {
        if ( item.Name != null && await _clusterHelper.IndexExistsAsync( item.Keyspace, item.Name ).ConfigureAwait( false ) )
            return;

        var kind = item.StatementType == StatementType.CreatePrimaryIndex ? "PRIMARY INDEX" : "INDEX";

        _logger?.LogInformation( "CREATE {kind} {indexName} ON {keyspace}", kind, item.Name, item.Keyspace );

        // GSI may reject CREATE INDEX with "rebalance in progress" while the
        // index service is processing a prior CREATE INDEX or a
        // bucket-creation-triggered cluster rebalance. The shared
        // CouchbaseIndexRetry owns the single retry policy (backstop only).
        await CouchbaseIndexRetry.WithRebalanceRetryAsync(
            () => ExecuteIndexStatementAsync( item, cancellationToken ),
            _logger,
            $"{kind} {item.Name}" ).ConfigureAwait( false );

        // Root-cause fix for the rebalance collision: do not let the NEXT
        // CREATE start until this index is Ready. Skip for deferred-build
        // indexes -- those stay non-Ready until a later BUILD INDEX (the
        // squash codegen path), so waiting here would hang.
        var isDeferred = item.Statement != null
            && item.Statement.Contains( "defer_build", StringComparison.OrdinalIgnoreCase );
        if ( !isDeferred )
        {
            var watchPrimaryUnnamed = item.StatementType == StatementType.CreatePrimaryIndex
                && string.IsNullOrWhiteSpace( item.Name );
            await CouchbaseIndexRetry.WaitForIndexReadyAsync(
                _clusterHelper.Cluster,
                item.Keyspace.BucketName,
                item.Name,
                watchPrimaryUnnamed ).ConfigureAwait( false );
        }
    }

    private async Task UpdateStatementAsync( StatementItem item )
    {
        _logger?.LogInformation( "UPDATE STATEMENT ON {keyspace}", item.Keyspace );
        await _clusterHelper.QueryExecuteAsync( item.Statement ).ConfigureAwait( false );
    }

    // helpers

    private Task<bool> KeyspaceExistsAsync( KeyspaceRef keyspace ) => keyspace.HasCollectionName
        ? _clusterHelper.CollectionExistsAsync( keyspace.BucketName, keyspace.ScopeName ?? DefaultName, keyspace.CollectionName )
        : _clusterHelper.BucketExistsAsync( keyspace.BucketName );

    // The query service learns about a new bucket, scope or collection a few seconds after the
    // cluster has it, so the next statement can fail with "not found". Only something that does
    // exist is worth the wait; a wrong name still fails at once.
    private static async Task WhenVisibleAsync( Func<Task> statement, Func<Task<bool>> exists, CancellationToken cancellationToken )
    {
        var elapsed = Stopwatch.StartNew();
        while ( true )
        {
            try
            {
                await statement().ConfigureAwait( false );
                return;
            }
            catch ( CouchbaseException ex ) when ( elapsed.Elapsed < VisibleTimeout && IsNotFound( ex ) )
            {
                if ( !await exists().ConfigureAwait( false ) )
                    throw;
            }

            await Task.Delay( TimeSpan.FromMilliseconds( 500 ), cancellationToken ).ConfigureAwait( false );
        }
    }

    // 12003 keyspace not found, 12021 scope not found; the message carries the server's code and text
    private static bool IsNotFound( CouchbaseException ex ) =>
        ex.ToString().Contains( "not found in CB datastore", StringComparison.OrdinalIgnoreCase );

    private async Task CreateBucketAndWaitForReadyAsync( BucketSettings bucketSettings, CancellationToken operationCancelToken )
    {
        if ( await _clusterHelper.BucketExistsAsync( bucketSettings.Name ).ConfigureAwait( false ) )
            return;

        _logger?.LogInformation( "CREATE BUCKET `{bucketName}`", bucketSettings.Name );

        await _clusterHelper.Cluster.Buckets.CreateBucketAsync( bucketSettings )
            .ConfigureAwait( false );

        // wait for bucket

        await WaitHelper.WaitUntilAsync(
            async _ => await _clusterHelper.BucketExistsAsync( bucketSettings.Name ).ConfigureAwait( false ),
            new PauseRetryStrategy(),
            operationCancelToken
        );

        await _restApiService.WaitUntilBucketHealthyAsync( bucketSettings.Name, operationCancelToken ).ConfigureAwait( false );
        await _restApiService.WaitUntilClusterHealthyAsync( operationCancelToken ).ConfigureAwait( false );
    }
}
