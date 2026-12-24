//#define INTEGRATIONS
using System.Globalization;
using Hyperbee.Migrations.Providers.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
    public async Task CreateLockAsync_has_exactly_one_winner_when_runners_race_for_an_expired_lock()
    {
        var (store, table) = await BuildStoreAsync( "lock_race" );
        await SeedLockAsync( table, "-1 hour" );

        // Hold the expired row so both runners are committed to a takeover and queued
        // on it before either can proceed. Releasing it then lets them race for real.
        await using var gate = await _dataSource.OpenConnectionAsync();
        await using var transaction = await gate.BeginTransactionAsync();
        await using ( var hold = new NpgsqlCommand( $"SELECT 1 FROM {table} FOR UPDATE", gate, transaction ) )
            await hold.ExecuteScalarAsync();

        var runners = new[] { TryLockAsync( store ), TryLockAsync( store ) };
        await WaitForBlockedSessionsAsync( runners.Length );
        await transaction.CommitAsync();

        var locks = await Task.WhenAll( runners );
        Assert.AreEqual( 1, locks.Count( x => x != null ), "exactly one runner may hold the lock" );

        locks.Single( x => x != null ).Dispose();
        Assert.AreEqual( 0L, await CountAsync( table ) );
    }

    [TestMethod]
    public async Task Disposing_a_lost_lock_leaves_the_successors_row()
    {
        var (store, table) = await BuildStoreAsync( "lock_release" );

        // The first runner loses its row while it still believes it holds the lock.
        var first = await store.CreateLockAsync();
        await ExecuteAsync( $"DELETE FROM {table}" );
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

    // The lock lifetime is bound as an interval parameter, so the statement text does
    // not depend on the runner's locale. It used to be interpolated as
    // INTERVAL '{maxLifetime.TotalSeconds} SECONDS', and TotalSeconds is a double, which
    // an interpolated string formats with CurrentCulture.
    //
    // FAILS ON b19e423: under a culture whose decimal separator is a comma, a fractional
    // LockMaxLifetime rendered a decimal comma into the interval literal.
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
        Action<PostgresMigrationOptions> configure = null )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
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

    // Polls the server's own view of who is waiting, so the race does not depend on timing.
    private static async Task WaitForBlockedSessionsAsync( int expected )
    {
        using var timeout = new CancellationTokenSource( TimeSpan.FromSeconds( 30 ) );
        while ( await ScalarAsync<long>(
            "SELECT COUNT(*) FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'" ) < expected )
        {
            await Task.Delay( 20, timeout.Token );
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
}

#endif
