using Hyperbee.Migrations.Providers.Sqlite;
using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Tests.Providers.Sqlite;

// A connection factory subclass that counts the connections the provider opens and
// can hold one open until the test lets it through.
//
// It serves two purposes. The counter proves a code path went through the factory at
// all, which is what a consumer's override of OpenConnectionAsync depends on. The
// gate interleaves two runners deterministically, with no sleeps: the test awaits
// Reached, does the other runner's work, then calls Release.
internal sealed class GatedConnectionFactory( string connectionString ) : SqliteConnectionFactory( connectionString )
{
    private int _opens;
    private readonly TaskCompletionSource _gate = new( TaskCreationOptions.RunContinuationsAsynchronously );
    private readonly TaskCompletionSource _reached = new( TaskCreationOptions.RunContinuationsAsynchronously );

    /// <summary>How many connections this factory has been asked to open.</summary>
    public int Opens => Volatile.Read( ref _opens );

    /// <summary>The 1-based open to hold, counted over this factory's whole lifetime. -1 gates nothing.</summary>
    public int GateOnOpen { get; set; } = -1;

    /// <summary>Completes when the gated open is reached, before the connection is opened.</summary>
    public Task Reached => _reached.Task;

    /// <summary>Lets the gated open proceed.</summary>
    public void Release() => _gate.TrySetResult();

    public override async Task<SqliteConnection> OpenConnectionAsync( CancellationToken cancellationToken = default )
    {
        if ( Interlocked.Increment( ref _opens ) == GateOnOpen )
        {
            _reached.TrySetResult();
            await _gate.Task.ConfigureAwait( false );
        }

        return await base.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );
    }
}
