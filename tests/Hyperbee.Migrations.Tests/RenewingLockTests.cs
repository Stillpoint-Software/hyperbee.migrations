using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests;

[TestClass]
public class RenewingLockTests
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds( 60 );

    [TestMethod]
    public async Task Keeps_renewing_after_a_failed_attempt()
    {
        var calls = 0;
        var renewedAgain = new TaskCompletionSource( TaskCreationOptions.RunContinuationsAsynchronously );

        using var held = new RenewingLock( Lifetime, _ =>
        {
            if ( ++calls == 1 )
                throw new InvalidOperationException( "connection lost" );

            renewedAgain.TrySetResult();
            return Task.FromResult( true );
        }, () => { }, NullLogger.Instance );

        await renewedAgain.Task.WaitAsync( TimeSpan.FromSeconds( 10 ) );
    }

    [TestMethod]
    public async Task Stops_renewing_when_another_runner_holds_the_lock()
    {
        var calls = 0;

        using var held = new RenewingLock( Lifetime, _ =>
        {
            Interlocked.Increment( ref calls );
            return Task.FromResult( false );
        }, () => { }, NullLogger.Instance );

        await Task.Delay( Lifetime * 5 );
        Assert.AreEqual( 1, calls );
    }

    [TestMethod]
    public async Task Releases_once_and_only_after_renewal_has_stopped()
    {
        var renewing = new TaskCompletionSource( TaskCreationOptions.RunContinuationsAsynchronously );
        var active = false;
        var releases = 0;
        var releasedWhileRenewing = false;

        var held = new RenewingLock( Lifetime, async stop =>
        {
            active = true;
            renewing.TrySetResult();
            try { await Task.Delay( Timeout.Infinite, stop ); }
            finally { active = false; }
            return true;
        }, () => { releases++; releasedWhileRenewing = active; }, NullLogger.Instance );

        await renewing.Task.WaitAsync( TimeSpan.FromSeconds( 10 ) );
        held.Dispose();
        held.Dispose();

        Assert.AreEqual( 1, releases );
        Assert.IsFalse( releasedWhileRenewing );
    }
}
