//#define INTEGRATIONS
using Couchbase;
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations.Integration.Tests.Container.Couchbase;
using Hyperbee.Migrations.Providers.Couchbase;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Migration-lock semantics against a real Couchbase, completing the set begun by
// PostgresLockIntegrationTests, MongoDBLockIntegrationTests and the SQLite record-store
// tests. Couchbase was the last provider with no record-store lock coverage at any tier.
//
// Couchbase does not hold the lock itself: CreateLockAsync delegates to
// Couchbase.Extensions.Locks RequestMutexAsync and then AutoRenew, so ownership and
// renewal belong to that library. These tests pin the behaviour this provider depends on
// -- mutual exclusion, renewal past the expire interval, and expiry once renewal stops --
// so an upgrade of that package cannot change it silently.

[TestClass]
[DoNotParallelize]
// LocalOnly: heavy container-based integration test; excluded from the gating CI matrix
// (does not gate the NuGet publish). Runs locally / on demand, the same tier every other
// Couchbase integration test uses.
[TestCategory( "LocalOnly" )]
public class CouchbaseLockIntegrationTests
{
    private static IsolatedCouchbaseContainer _container;

    [ClassInitialize( InheritanceBehavior.None )]
    public static async Task ClassSetup( TestContext context ) =>
        _container = await IsolatedCouchbaseContainer.StartAsync( CancellationToken.None );

    [ClassCleanup( InheritanceBehavior.None )]
    public static async Task ClassCleanup()
    {
        if ( _container != null )
            await _container.DisposeAsync();
    }

    private static CouchbaseMigrationOptions Options(
        string lockName,
        TimeSpan? expireInterval = null,
        TimeSpan? maxLifetime = null,
        TimeSpan? renewInterval = null ) => new()
        {
            BucketName = _container.BucketName,
            ScopeName = "_default",
            CollectionName = "_default",
            LockName = $"{lockName}-{Guid.NewGuid():n}",
            LockExpireInterval = expireInterval ?? TimeSpan.FromMinutes( 5 ),
            LockMaxLifetime = maxLifetime ?? TimeSpan.FromHours( 1 ),
            LockRenewInterval = renewInterval ?? TimeSpan.FromMinutes( 2 )
        };

    // CreateLockAsync reaches only the cluster provider and the options. The bootstrapper
    // and the REST service belong to InitializeAsync, so they are never called here.
    private static CouchbaseRecordStore BuildStore( CouchbaseMigrationOptions options ) =>
        new( new FixedClusterProvider( _container.ClusterHandle ),
            options,
            bootstrapper: null,
            restApiService: null,
            NullLogger<CouchbaseRecordStore>.Instance );

    // Hands out the container's already-connected cluster. The provider's own
    // implementation builds and owns a cluster, which is the test container's job here.
    private sealed class FixedClusterProvider( ICluster cluster ) : IClusterProvider
    {
        public ValueTask<ICluster> GetClusterAsync() => new( cluster );

        public ValueTask DisposeAsync() => default;

        // The container owns the cluster's lifetime, so neither disposal closes it.
        public void Dispose() { }
    }

    [TestMethod]
    public async Task CreateLockAsync_acquires_and_releases()
    {
        var options = Options( nameof( CreateLockAsync_acquires_and_releases ) );

        ( await BuildStore( options ).CreateLockAsync() ).Dispose();

        // The same name is free again once the first holder released it.
        ( await BuildStore( options ).CreateLockAsync() ).Dispose();
    }

    [TestMethod]
    public async Task CreateLockAsync_refuses_a_live_lock()
    {
        var options = Options( nameof( CreateLockAsync_refuses_a_live_lock ) );

        using ( await BuildStore( options ).CreateLockAsync() )
        {
            await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>(
                async () => await BuildStore( options ).CreateLockAsync() );
        }
    }

    [TestMethod]
    public async Task CreateLockAsync_keeps_a_held_lock_past_its_expire_interval()
    {
        // Renewal every second against a two-second expiry. Without AutoRenew the mutex
        // would lapse inside the wait below and a second runner could take it.
        var options = Options(
            nameof( CreateLockAsync_keeps_a_held_lock_past_its_expire_interval ),
            expireInterval: TimeSpan.FromSeconds( 2 ),
            maxLifetime: TimeSpan.FromMinutes( 5 ),
            renewInterval: TimeSpan.FromSeconds( 1 ) );

        using ( await BuildStore( options ).CreateLockAsync() )
        {
            await Task.Delay( TimeSpan.FromSeconds( 5 ) );

            await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>(
                async () => await BuildStore( options ).CreateLockAsync() );
        }
    }

    [TestMethod]
    public async Task CreateLockAsync_takes_over_a_lock_whose_renewal_has_stopped()
    {
        // AutoRenew stops at LockMaxLifetime, which is the cap that keeps a crashed runner
        // from holding the lock forever. Past it the mutex expires and the next runner takes it.
        var options = Options(
            nameof( CreateLockAsync_takes_over_a_lock_whose_renewal_has_stopped ),
            expireInterval: TimeSpan.FromSeconds( 2 ),
            maxLifetime: TimeSpan.FromSeconds( 1 ),
            renewInterval: TimeSpan.FromMilliseconds( 500 ) );

        var abandoned = await BuildStore( options ).CreateLockAsync();

        // Outlive the cap plus one whole expire interval.
        await Task.Delay( TimeSpan.FromSeconds( 5 ) );

        ( await BuildStore( options ).CreateLockAsync() ).Dispose();

        abandoned.Dispose();
    }

    [TestMethod]
    public async Task Disposing_a_lock_twice_does_not_throw()
    {
        var options = Options( nameof( Disposing_a_lock_twice_does_not_throw ) );

        var held = await BuildStore( options ).CreateLockAsync();
        held.Dispose();
        held.Dispose();
    }

    [TestMethod]
    public async Task CreateLockAsync_leaves_a_different_lock_name_alone()
    {
        // The lock name is the mutex's document key, so two differently named locks in one
        // collection do not exclude each other.
        var first = Options( nameof( CreateLockAsync_leaves_a_different_lock_name_alone ) );
        var second = Options( nameof( CreateLockAsync_leaves_a_different_lock_name_alone ) );

        using ( await BuildStore( first ).CreateLockAsync() )
        using ( await BuildStore( second ).CreateLockAsync() )
        {
        }
    }
}

#endif
