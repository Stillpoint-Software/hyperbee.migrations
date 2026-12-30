//#define INTEGRATIONS
using Hyperbee.Migrations.Integration.Tests.Container.MongoDb;
using Hyperbee.Migrations.Providers.MongoDB;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Migration-lock semantics against a real MongoDB, mirroring
// PostgresLockIntegrationTests: expired-lock takeover, mutual exclusion between
// overlapping runners, and release scoped to the acquisition that holds the row.
//
// None of this is observable without the server. The lock is decided by one
// conditional upsert, and the release by a filter the server evaluates.
//
// MongoDB had no record-store lock coverage at any tier before this file, which
// is how an unscoped release survived: a runner that outlived its lock deleted
// whatever row it found, including its successor's.

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): the shared MongoDB container from the assembly fixture, no
// Docker image build, seconds to run.
[TestCategory( "Gating" )]
public class MongoDBLockIntegrationTests
{
    // Mirrors the provider's own private lock document, so the driver serializes
    // it to the same shape: _id, plus DateTimeOffset as { DateTime, Ticks, Offset }.
    private record LockDoc( int Id, DateTimeOffset LockedOn, DateTimeOffset ReleaseOn );

    private static MongoDBMigrationOptions UniqueOptions( string testName ) => new()
    {
        DatabaseName = "migration",
        CollectionName = $"lock-{testName.ToLowerInvariant()}-{Guid.NewGuid():n}",
        LockMaxLifetime = TimeSpan.FromHours( 1 )
    };

    private static MongoDBRecordStore BuildStore( MongoDBMigrationOptions options, LogMessages log = null ) =>
        new( MongoDbTestContainer.Client, options,
            log == null
                ? Microsoft.Extensions.Logging.Abstractions.NullLogger<MongoDBRecordStore>.Instance
                : new LoggerFactory( [log] ).CreateLogger<MongoDBRecordStore>() );

    private static IMongoCollection<LockDoc> Locks( MongoDBMigrationOptions options ) =>
        MongoDbTestContainer.Client
            .GetDatabase( options.DatabaseName )
            .GetCollection<LockDoc>( options.CollectionName );

    private static Task SeedExpiredLockAsync( MongoDBMigrationOptions options )
    {
        var past = DateTimeOffset.UtcNow.AddHours( -1 );
        return Locks( options ).InsertOneAsync( new LockDoc( 1, past, past.AddMinutes( 1 ) ) );
    }

    private static async Task<LockDoc> ReadLockAsync( MongoDBMigrationOptions options ) =>
        await Locks( options ).Find( x => x.Id == 1 ).FirstOrDefaultAsync();

    private static Task CleanupAsync( MongoDBMigrationOptions options ) =>
        MongoDbTestContainer.Client
            .GetDatabase( options.DatabaseName )
            .DropCollectionAsync( options.CollectionName );

    [TestMethod]
    [TestCategory( "MongoDB" )]
    public async Task CreateLockAsync_takes_over_an_expired_lock()
    {
        var options = UniqueOptions( nameof( CreateLockAsync_takes_over_an_expired_lock ) );
        await SeedExpiredLockAsync( options );

        try
        {
            using ( await BuildStore( options ).CreateLockAsync() )
            {
                var held = await ReadLockAsync( options );
                Assert.IsNotNull( held, "the taking-over runner must hold a row" );
                Assert.IsTrue( held.ReleaseOn > DateTimeOffset.UtcNow, "the row must be live" );
            }
        }
        finally
        {
            await CleanupAsync( options );
        }
    }

    [TestMethod]
    [TestCategory( "MongoDB" )]
    public async Task CreateLockAsync_refuses_a_live_lock_and_leaves_it_in_place()
    {
        var options = UniqueOptions( nameof( CreateLockAsync_refuses_a_live_lock_and_leaves_it_in_place ) );

        try
        {
            using ( await BuildStore( options ).CreateLockAsync() )
            {
                var holder = await ReadLockAsync( options );

                await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>(
                    async () => await BuildStore( options ).CreateLockAsync() );

                var after = await ReadLockAsync( options );
                Assert.AreEqual( holder.LockedOn, after.LockedOn,
                    "a refused contender must not disturb the live row" );
            }
        }
        finally
        {
            await CleanupAsync( options );
        }
    }

    [TestMethod]
    [TestCategory( "MongoDB" )]
    public async Task CreateLockAsync_has_only_one_winner_across_concurrent_contenders()
    {
        var options = UniqueOptions( nameof( CreateLockAsync_has_only_one_winner_across_concurrent_contenders ) );
        await SeedExpiredLockAsync( options );

        try
        {
            const int contenders = 8;
            var ready = new TaskCompletionSource( TaskCreationOptions.RunContinuationsAsynchronously );

            var attempts = Enumerable.Range( 0, contenders ).Select( async _ =>
            {
                await ready.Task;
                try
                {
                    var held = await BuildStore( options ).CreateLockAsync();
                    return held;
                }
                catch ( MigrationLockUnavailableException )
                {
                    return null;
                }
            } ).ToArray();

            ready.SetResult();
            var results = await Task.WhenAll( attempts );
            var winners = results.Where( x => x != null ).ToArray();

            Assert.AreEqual( 1, winners.Length,
                $"exactly one runner may take over an expired lock, but {winners.Length} of {contenders} did" );

            foreach ( var winner in winners )
                winner.Dispose();
        }
        finally
        {
            await CleanupAsync( options );
        }
    }

    [TestMethod]
    [TestCategory( "MongoDB" )]
    public async Task Disposing_a_lost_lock_leaves_the_successors_row()
    {
        var options = UniqueOptions( nameof( Disposing_a_lost_lock_leaves_the_successors_row ) );

        try
        {
            var stale = await BuildStore( options ).CreateLockAsync();

            // Expire the lock, as if the runner had been unable to renew it.
            await Locks( options ).UpdateOneAsync( x => x.Id == 1,
                Builders<LockDoc>.Update.Set( x => x.ReleaseOn, DateTimeOffset.UtcNow.AddMinutes( -1 ) ) );

            using var successor = await BuildStore( options ).CreateLockAsync();
            var held = await ReadLockAsync( options );
            Assert.IsNotNull( held, "the successor must hold a row before the stale runner finishes" );

            // The stale runner finishes last and releases a lock it no longer holds.
            stale.Dispose();

            var after = await ReadLockAsync( options );
            Assert.IsNotNull( after, "the successor's row must survive the stale runner's release" );
            Assert.AreEqual( held.LockedOn, after.LockedOn,
                "the surviving row must still be the successor's" );
        }
        finally
        {
            await CleanupAsync( options );
        }
    }

    [TestMethod]
    [TestCategory( "MongoDB" )]
    public async Task Disposing_a_lock_removes_its_own_row()
    {
        var options = UniqueOptions( nameof( Disposing_a_lock_removes_its_own_row ) );

        try
        {
            ( await BuildStore( options ).CreateLockAsync() ).Dispose();

            Assert.IsNull( await ReadLockAsync( options ),
                "releasing the lock it holds must remove the row" );
        }
        finally
        {
            await CleanupAsync( options );
        }
    }

    [TestMethod]
    [TestCategory( "MongoDB" )]
    public async Task CreateLockAsync_reports_only_a_takeover()
    {
        var options = UniqueOptions( nameof( CreateLockAsync_reports_only_a_takeover ) );
        var log = new LogMessages();

        try
        {
            ( await BuildStore( options, log ).CreateLockAsync() ).Dispose();
            Assert.IsFalse( log.Any( x => x.Contains( "Lock expired on" ) ), "nothing expired" );

            await SeedExpiredLockAsync( options );
            ( await BuildStore( options, log ).CreateLockAsync() ).Dispose();
            Assert.AreEqual( 1, log.Count( x => x.Contains( "Lock expired on" ) ),
                "a takeover is reported exactly once" );
        }
        finally
        {
            await CleanupAsync( options );
        }
    }

    [TestMethod]
    [TestCategory( "MongoDB" )]
    public async Task CreateLockAsync_wraps_a_database_error()
    {
        var options = UniqueOptions( nameof( CreateLockAsync_wraps_a_database_error ) );
        var unreachable = new MongoClient( "mongodb://127.0.0.1:1/?serverSelectionTimeoutMS=250&connectTimeoutMS=250" );
        var store = new MongoDBRecordStore( unreachable, options,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<MongoDBRecordStore>.Instance );

        var ex = await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>(
            async () => await store.CreateLockAsync() );

        Assert.IsNotNull( ex.InnerException, "the driver exception must be preserved" );
    }

    private sealed class LogMessages : List<string>, ILoggerProvider, ILogger
    {
        public ILogger CreateLogger( string categoryName ) => this;
        public IDisposable BeginScope<TState>( TState state ) => null;
        public bool IsEnabled( LogLevel logLevel ) => true;
        public void Log<TState>( LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter ) =>
            Add( formatter( state, exception ) );
        public void Dispose() { }
    }
}

#endif
