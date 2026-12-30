using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.LongRun;

// What every provider must guarantee while one migration runs for a long time. A migration
// that runs for days against a one-hour lock is the same case as one that runs for seconds
// against a two-second lock. Each provider is a subclass; SQLite's is in the unit suite.
public abstract class LongRunTests
{
    protected const int LockSeconds = 2;

    // Two calls with the same run name share a ledger and a lock.
    protected abstract void Register( IServiceCollection services, string run, Action<MigrationOptions> configure );

    // One small unit of a long migration's work, committed on its own.
    protected virtual Task RunBatchAsync( string run, CancellationToken cancellationToken ) => Task.Delay( 50, cancellationToken );

    [TestMethod]
    public async Task No_other_runner_starts_while_a_migration_outlasts_the_lock()
    {
        var run = NewRun();
        var second = new LongRunProbe();
        Exception secondFailure = null;

        var first = new LongRunProbe
        {
            Body = async cancellationToken =>
            {
                var elapsed = System.Diagnostics.Stopwatch.StartNew();
                while ( elapsed.Elapsed < TimeSpan.FromSeconds( LockSeconds * 2.5 ) )
                    await RunBatchAsync( run, cancellationToken );

                secondFailure = await CatchAsync( () => InAnotherProcess( () => RunAsync( run, second ) ) );
                await Task.Delay( 500, cancellationToken );
            }
        };

        await RunAsync( run, first );

        Assert.IsNull( secondFailure, $"the second runner must skip its run, but failed: {secondFailure}" );
        Assert.AreEqual( 0, second.Started, "the second runner must not run anything" );
        Assert.AreEqual( 1, first.Started );
        Assert.IsTrue( first.NextRan );
    }

    protected static string NewRun() => $"longrun{Guid.NewGuid():N}";

    protected async Task RunAsync( string run, LongRunProbe probe, Action<MigrationOptions> configure = null, CancellationToken cancellationToken = default )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
        services.AddSingleton( probe );
        Register( services, run, options =>
        {
            options.Assemblies.Add( new LongRunMigrations() );
            options.Profiles.Add( LongRunProbe.Profile );
            configure?.Invoke( options );
        } );

        await using var host = services.BuildServiceProvider();
        var runner = new MigrationRunner(
            host.GetRequiredService<IMigrationRecordStore>(),
            host.GetRequiredService<MigrationOptions>(),
            host.GetRequiredService<ILoggerFactory>() );

        await runner.RunAsync( cancellationToken );
    }

    // Starts without the current migration's ambient state, such as its open transaction.
    private static Task InAnotherProcess( Func<Task> action )
    {
        using ( ExecutionContext.SuppressFlow() )
            return Task.Run( action );
    }

    protected static async Task<Exception> CatchAsync( Func<Task> action )
    {
        try
        {
            await action();
            return null;
        }
        catch ( Exception ex )
        {
            return ex;
        }
    }

    private sealed class LongRunMigrations : Assembly
    {
        public override Type[] GetTypes() => [typeof( LongMigration ), typeof( NextMigration )];
    }
}

public class LongRunProbe
{
    public const string Profile = "long-run";

    public Func<CancellationToken, Task> Body { get; set; }
    public int Started { get; set; }
    public bool NextRan { get; set; }
}

[Migration( 1, null, null, true, LongRunProbe.Profile )]
public class LongMigration( LongRunProbe probe ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
    {
        probe.Started++;
        return probe.Body?.Invoke( cancellationToken ) ?? Task.CompletedTask;
    }
}

[Migration( 2, null, null, true, LongRunProbe.Profile )]
public class NextMigration( LongRunProbe probe ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default )
    {
        probe.NextRan = true;
        return Task.CompletedTask;
    }
}
