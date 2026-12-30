using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations;

// Holds a lock for as long as the run takes. The stored lock has an expiry, so that a
// runner that died does not block the next one, and this renews it until disposed.
internal sealed class RenewingLock : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private readonly Action _release;
    private readonly Task _renewing;
    private int _disposed;

    // renew extends the stored lock, and returns false when another runner holds it.
    public RenewingLock( TimeSpan lifetime, Func<CancellationToken, Task<bool>> renew, Action release, ILogger logger )
    {
        _release = release;
        _renewing = lifetime > TimeSpan.Zero
            ? Task.Run( () => RenewAsync( lifetime, renew, logger, _stop.Token ) )
            : Task.CompletedTask;
    }

    private static async Task RenewAsync( TimeSpan lifetime, Func<CancellationToken, Task<bool>> renew, ILogger logger, CancellationToken stop )
    {
        // Two renewals can fail before the lock expires. The upper bound keeps a very
        // long lifetime within what Task.Delay accepts.
        var interval = TimeSpan.FromTicks( Math.Min( lifetime.Ticks / 3, TimeSpan.TicksPerHour ) );

        while ( true )
        {
            try
            {
                await Task.Delay( interval, stop ).ConfigureAwait( false );

                if ( !await renew( stop ).ConfigureAwait( false ) )
                {
                    logger.LogCritical( "The migration lock was lost while migrations are running. Another runner may start." );
                    return;
                }
            }
            catch ( Exception ) when ( stop.IsCancellationRequested )
            {
                return;
            }
            catch ( Exception ex )
            {
                logger.LogWarning( ex, "Unable to renew the migration lock; will retry" );
            }
        }
    }

    public void Dispose()
    {
        if ( Interlocked.CompareExchange( ref _disposed, 1, 0 ) != 0 )
            return;

        _stop.Cancel();
        _renewing.GetAwaiter().GetResult();
        _stop.Dispose();

        _release();
    }
}
