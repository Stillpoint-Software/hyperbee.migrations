#nullable enable
using Microsoft.Extensions.Logging;

namespace Hyperbee.Migrations.Providers.OpenSearch.Internal.Locking;

// Auto-renewing lock handle ported from AerospikeRecordStore.LockHandle, with
// OpenSearch-specific deltas:
//   - CAS via if_seq_no/if_primary_term (OpenSearch's optimistic-concurrency
//     primitives; tracked across renewals)
//   - Realtime GET on takeover decisions (NF-1 from assessment 0002 —
//     refresh-lag would otherwise produce false-positive takeovers)
//
// Disposal stops the renewal loop and best-effort deletes the lock document.

internal sealed class LockHandle : IDisposable
{
    private readonly OpenSearchRecordStore _store;
    private readonly string _lockId;
    private readonly CancellationTokenSource _renewCts;
    private readonly Task _renewTask;

    private long _seqNo;
    private long _primaryTerm;
    private int _disposed;

    public LockHandle(
        OpenSearchRecordStore store,
        string lockId,
        long seqNo,
        long primaryTerm )
    {
        _store = store;
        _lockId = lockId;
        _seqNo = seqNo;
        _primaryTerm = primaryTerm;

        _renewCts = new CancellationTokenSource();
        _renewTask = RenewLockLoopAsync( _renewCts.Token );
    }

    private async Task RenewLockLoopAsync( CancellationToken cancellationToken )
    {
        try
        {
            while ( !cancellationToken.IsCancellationRequested )
            {
                try
                {
                    await Task.Delay( _store.Options.LockRenewInterval, _store.TimeProvider, cancellationToken )
                        .ConfigureAwait( false );
                }
                catch ( OperationCanceledException )
                {
                    return;
                }

                try
                {
                    var (newSeq, newTerm) = await _store.RenewLockAsync(
                        _lockId, _seqNo, _primaryTerm, cancellationToken
                    ).ConfigureAwait( false );

                    _seqNo = newSeq;
                    _primaryTerm = newTerm;

                    _store.Logger.LogDebug(
                        "Lock {lockId} renewed (seq={seq}, term={term})",
                        _lockId, _seqNo, _primaryTerm );
                }
                catch ( MigrationLockUnavailableException )
                {
                    // CAS conflict during renewal — another runner has taken over the lock
                    _store.Logger.LogCritical(
                        "Lock {lockId} renewal failed: another runner has taken the lock.", _lockId );

                    return;
                }
                catch ( OperationCanceledException )
                {
                    return;
                }
                catch ( Exception ex )
                {
                    // Transient errors retry on next loop iteration. The TTL math
                    // (LockStaleAfter > 2 * LockRenewInterval) gives us a buffer.
                    _store.Logger.LogWarning( ex,
                        "Lock {lockId} transient renewal error; will retry", _lockId );
                }
            }
        }
        catch ( Exception ex )
        {
            // Defensive: never let an unhandled exception escape a fire-and-forget task.
            _store.Logger.LogError( ex, "Lock {lockId} renewal loop unexpected error", _lockId );
        }
    }

    public void Dispose()
    {
        if ( Interlocked.CompareExchange( ref _disposed, 1, 0 ) != 0 )
            return;

        _store.Logger.LogInformation( "Disposing lock {lockId}", _lockId );

        try
        {
            _renewCts.Cancel();
            try { _renewTask.GetAwaiter().GetResult(); }
            catch ( OperationCanceledException ) { /* expected */ }
            catch ( Exception ex )
            {
                _store.Logger.LogWarning( ex, "Lock {lockId} renew task threw during shutdown", _lockId );
            }
        }
        finally
        {
            _renewCts.Dispose();
        }

        // Best-effort delete with current CAS values. If 409 (someone else has the lock now),
        // log and move on — they'll own cleanup.
        try
        {
            _store.ReleaseLockAsync( _lockId, _seqNo, _primaryTerm )
                .GetAwaiter().GetResult();
        }
        catch ( Exception ex )
        {
            _store.Logger.LogWarning( ex,
                "Lock {lockId} release failed; lock may be cleaned up by takeover or TTL", _lockId );
        }
    }
}
