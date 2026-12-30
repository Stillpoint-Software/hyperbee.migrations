//#define INTEGRATIONS
using Aerospike.Client;
using Hyperbee.Migrations.Integration.Tests.Container.Aerospike;
using Hyperbee.Migrations.Providers.Aerospike;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

[TestClass]
// Gating (ADR-0031): the shared container, no image build, seconds to run.
[TestCategory( "Gating" )]
public class AerospikeLockIntegrationTests
{
    [TestMethod]
    public async Task A_runner_that_lost_its_lock_leaves_the_lock_of_the_next_one()
    {
        var set = $"lock_{Guid.NewGuid():N}";
        var log = new CriticalCounter();

        await using var firstRunner = Runner( set, log );
        await using var secondRunner = Runner( set, new CriticalCounter() );

        var first = await Store( firstRunner ).CreateLockAsync();

        // Stands in for an outage in which the lock expired.
        await AerospikeTestContainer.AsyncClient.Delete( null, CancellationToken.None, new Key( "test", set, "migration_lock" ) );

        using ( await Store( secondRunner ).CreateLockAsync() )
        {
            // Longer than the lifetime, so the second runner has renewed its lock too.
            await Task.Delay( TimeSpan.FromSeconds( 5 ) );

            Assert.AreEqual( 1, log.Count );

            first.Dispose();

            await Assert.ThrowsExactlyAsync<MigrationLockUnavailableException>( () => Store( firstRunner ).CreateLockAsync() );
        }

        // The second runner released its own lock.
        ( await Store( firstRunner ).CreateLockAsync() ).Dispose();
    }

    private static IMigrationRecordStore Store( IServiceProvider runner ) => runner.GetRequiredService<IMigrationRecordStore>();

    private static ServiceProvider Runner( string set, ILoggerProvider log )
    {
        var services = new ServiceCollection();
        services.AddLogging( logging => logging.AddProvider( log ) );
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddSingleton( AerospikeTestContainer.AsyncClient );
        services.AddAerospikeMigrations( options =>
        {
            options.MigrationSet = set;
            options.LockExpireInterval = TimeSpan.FromSeconds( 4 );
            options.LockRenewInterval = TimeSpan.FromSeconds( 1 );
        } );

        return services.BuildServiceProvider();
    }

    private sealed class CriticalCounter : ILoggerProvider, ILogger
    {
        public int Count;

        public ILogger CreateLogger( string categoryName ) => this;
        public void Dispose() { }

        public IDisposable BeginScope<TState>( TState state ) => null;
        public bool IsEnabled( LogLevel logLevel ) => true;

        public void Log<TState>( LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter )
        {
            if ( logLevel == LogLevel.Critical )
                Interlocked.Increment( ref Count );
        }
    }
}
#endif
