//#define INTEGRATIONS
using System.Diagnostics;
using System.Globalization;
using Hyperbee.Migrations.Providers.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Migration-lock semantics against a real Postgres engine: expired-lock takeover,
// mutual exclusion between overlapping runners, and owner-scoped release. None of
// these is observable without the server, because the lock is decided in SQL.
//
// Each test uses its own schema in one shared container.

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): one shared Postgres container, no Docker image build.
[TestCategory( "Gating" )]
public class PostgresLockIntegrationTests
{
    private static Testcontainers.PostgreSql.PostgreSqlContainer _container;
    private static NpgsqlDataSource _dataSource;

    [ClassInitialize( InheritanceBehavior.None )]
    public static async Task ClassSetup( TestContext context )
    {
        _container = new Testcontainers.PostgreSql.PostgreSqlBuilder( "postgres:16-alpine" )
            .WithDatabase( "locks" )
            .WithUsername( "locks" )
            .WithPassword( "locks" )
            .WithCleanUp( true )
            .Build();
        await _container.StartAsync();
        _dataSource = NpgsqlDataSource.Create( _container.GetConnectionString() );
    }

    [ClassCleanup( InheritanceBehavior.None )]
    public static async Task ClassCleanup()
    {
        if ( _dataSource != null )
            await _dataSource.DisposeAsync();
        if ( _container != null )
            await _container.DisposeAsync();
    }

    // Runners that start together create the tables before any of them can hold the lock.
    [TestMethod]
    public async Task InitializeAsync_can_run_beside_itself_on_a_new_schema()
    {
        for ( var round = 0; round < 10; round++ )
        {
            var schema = $"init_race_{round}";
            await Task.WhenAll( Enumerable.Range( 0, 8 ).Select( _ => Task.Run( () => BuildStoreAsync( schema ) ) ) );
        }
    }

    [TestMethod]
    public async Task CreateLockAsync_takes_over_an_expired_lock()
    {
        var (store, table) = await BuildStoreAsync( "lock_expired" );
        await SeedLockAsync( table, "-1 hour" );

        using ( await store.CreateLockAsync() )
        {
            Assert.IsTrue( await ScalarAsync<bool>( $"SELECT release_on > NOW() FROM {table}" ),
                "the new holder must own a live row" );
        }

        Assert.AreEqual( 0L, await CountAsync( table ), "release must remove the holder's own row" );
    }

    [TestMethod]
    public async Task CreateLockAsync_refuses_a_live_lock_and_leaves_it_in_place()
    {
        var (store, table) = await BuildStoreAsync( "lock_live" );
        await SeedLockAsync( table, "1 hour" );
        var before = await ScalarAsync<string>( $"SELECT release_on::text FROM {table}" );

        await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( store.CreateLockAsync );

        Assert.AreEqual( before, await ScalarAsync<string>( $"SELECT release_on::text FROM {table}" ) );
    }

    [TestMethod]
    public async Task CreateLockAsync_reports_only_a_takeover()
    {
        var log = new LogMessages();
        var (store, table) = await BuildStoreAsync( "lock_log", log: log );

        ( await store.CreateLockAsync() ).Dispose();
        Assert.IsFalse( log.Any( x => x.Contains( "Lock expired on" ) ), "nothing expired" );

        await SeedLockAsync( table, "-1 hour" );
        ( await store.CreateLockAsync() ).Dispose();
        Assert.AreEqual( 1, log.Count( x => x.Contains( "Lock expired on" ) ) );
    }

    // The dangerous moment is between seeing that a lock has expired and writing a new one.
    // So this pauses one runner after its first statement, whatever that statement is, and
    // lets another acquire in full. An acquire that reads first and writes later resumes
    // from what it read, and both hold the lock. Racing the two for real does not show that:
    // Postgres queues them on the row, and one loses either way.
    [TestMethod]
    public async Task CreateLockAsync_has_one_winner_when_another_runner_acquires_after_its_first_statement()
    {
        var (store, table) = await BuildStoreAsync( "lock_race" );
        await SeedLockAsync( table, "-1 hour" );

        using var paused = new SemaphoreSlim( 0 );
        using var resume = new ManualResetEventSlim();
        using var tracing = new ActivitySource( "lock-race" );
        var pausedOnce = 0;
        ActivityTraceId? slowTrace = null;

        // Npgsql raises an activity for each command, on the thread that runs it.
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Npgsql" or "lock-race",
            Sample = ( ref ActivityCreationOptions<ActivityContext> _ ) => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if ( activity.Source.Name != "Npgsql" || activity.TraceId != slowTrace
                    || !activity.TagObjects.Any( tag => tag.Value is string text && text.Contains( table ) )
                    || Interlocked.Exchange( ref pausedOnce, 1 ) == 1 )
                    return;

                paused.Release();
                resume.Wait( TimeSpan.FromSeconds( 30 ) );
            }
        };
        ActivitySource.AddActivityListener( listener );

        var slow = Task.Run( async () =>
        {
            using var activity = tracing.StartActivity();
            slowTrace = activity!.TraceId;
            return await TryLockAsync( store );
        } );

        IDisposable fast;
        try
        {
            Assert.IsTrue( await paused.WaitAsync( TimeSpan.FromSeconds( 30 ) ), "the slow runner never paused" );
            fast = await TryLockAsync( store );
        }
        finally
        {
            resume.Set();
        }

        var locks = new[] { fast, await slow };
        Assert.AreEqual( 1, locks.Count( x => x != null ), "exactly one runner may hold the lock" );

        locks.Single( x => x != null ).Dispose();
        Assert.AreEqual( 0L, await CountAsync( table ) );
    }

    [TestMethod]
    public async Task Disposing_a_lost_lock_leaves_the_successors_row()
    {
        var (store, table) = await BuildStoreAsync( "lock_release" );

        // The first runner outlives its lock while it still believes it holds it.
        var first = await store.CreateLockAsync();
        await ExecuteAsync( $"UPDATE {table} SET release_on = NOW() - INTERVAL '1 second'" );
        using var second = await store.CreateLockAsync();

        first.Dispose();

        Assert.AreEqual( 1L, await CountAsync( table ), "the successor's row must survive" );
        await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( store.CreateLockAsync );
    }

    [TestMethod]
    public async Task CreateLockAsync_wraps_a_database_error()
    {
        var (store, table) = await BuildStoreAsync( "lock_error" );
        await ExecuteAsync( $"ALTER TABLE {table} ADD CONSTRAINT refuse_all CHECK (id = 0)" );

        var ex = await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( store.CreateLockAsync );

        Assert.IsInstanceOfType<PostgresException>( ex.InnerException );
    }

    // The lifetime used to be written into the SQL text, where this culture made it `1,5`.
    [TestMethod]
    public async Task CreateLockAsync_accepts_a_fractional_lifetime_on_a_comma_decimal_culture()
    {
        var (store, table) = await BuildStoreAsync(
            "lock_culture",
            opts => opts.LockMaxLifetime = TimeSpan.FromSeconds( 1.5 ) );

        var restore = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo( "de-DE" );

        try
        {
            using ( await store.CreateLockAsync() )
            {
                Assert.IsTrue( await ScalarAsync<bool>( $"SELECT release_on > NOW() FROM {table}" ),
                    "a fractional lifetime must still produce a live row" );
            }
        }
        finally
        {
            CultureInfo.CurrentCulture = restore;
        }

        Assert.AreEqual( 0L, await CountAsync( table ), "release must remove the holder's own row" );
    }

    private static async Task<(IMigrationRecordStore Store, string LockTable)> BuildStoreAsync(
        string schema,
        Action<PostgresMigrationOptions> configure = null,
        LogMessages log = null )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging( logging =>
        {
            if ( log != null )
                logging.AddProvider( log );
        } );
        services.AddSingleton( _dataSource );
        services.AddPostgresMigrations( opts =>
        {
            opts.SchemaName = schema;
            configure?.Invoke( opts );
        } );
        var provider = services.BuildServiceProvider();

        var store = provider.GetRequiredService<IMigrationRecordStore>();
        await store.InitializeAsync();
        return (store, $"{schema}.{provider.GetRequiredService<PostgresMigrationOptions>().LockName}");
    }

    private static async Task<IDisposable> TryLockAsync( IMigrationRecordStore store )
    {
        try
        {
            return await store.CreateLockAsync();
        }
        catch ( MigrationLockUnavailableException )
        {
            return null;
        }
    }

    private static Task SeedLockAsync( string table, string releaseIn ) => ExecuteAsync(
        $"INSERT INTO {table} (id, locked_on, release_on) VALUES (1, NOW() - INTERVAL '2 hours', NOW() + INTERVAL '{releaseIn}')" );

    private static Task<long> CountAsync( string table ) => ScalarAsync<long>( $"SELECT COUNT(*) FROM {table}" );

    private static async Task<T> ScalarAsync<T>( string sql )
    {
        await using var command = _dataSource.CreateCommand( sql );
        return (T) await command.ExecuteScalarAsync();
    }

    private static async Task ExecuteAsync( string sql )
    {
        await using var command = _dataSource.CreateCommand( sql );
        await command.ExecuteNonQueryAsync();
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
