using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Resources;

// The namespace matches the Resources folder on purpose: ResourceHelper looks a script up
// as {migration namespace}.{version}-{name}.*, which is then exactly the logical name that
// MSBuild gives Resources\{version}-{name}\*.
namespace Hyperbee.Migrations.Integration.Tests.Cassandra.Resources;

#if INTEGRATIONS

public static class CassandraFixture
{
    // Every fixture carries it, because other tests run each migration in this assembly
    // that has no profile.
    public const string Profile = "cassandra-runner";
}

[Migration( 1000, null, null, true, CassandraFixture.Profile )]
public class CreateShop( CassandraResourceRunner<CreateShop> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => runner.AllCqlFromAsync( cancellationToken );
}

[Migration( 2000, null, null, true, CassandraFixture.Profile )]
public class SeedShop( CassandraResourceRunner<SeedShop> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.CqlFromAsync( "seed.cql", TimeSpan.Zero, cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default ) =>
        runner.CqlFromAsync( "down.cql", TimeSpan.FromMinutes( 1 ), cancellationToken );
}

[Migration( 3000, null, null, true, CassandraFixture.Profile )]
public class BrokenShop( CassandraResourceRunner<BrokenShop> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => runner.AllCqlFromAsync( cancellationToken );
}

[Migration( 5000, null, null, true, CassandraFixture.Profile, Replaces = new long[] { 1000, 2000 } )]
public class SquashedShop : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        throw new InvalidOperationException( "must not run where 1000 and 2000 are applied" );
}

// Gives every row of a large table a new column that is made of two old ones.
[Migration( 8000, null, null, true, CassandraFixture.Profile )]
public class BackfillFullName( ISession session, BackfillProbe probe ) : Migration, IContinuousMigration
{
    public const int BatchSize = 100;

    private byte[] _position;
    private bool _done;

    public Task<bool> StartAsync( CancellationToken cancellationToken = default ) => Task.FromResult( true );

    // One batch. A row that already has a value is passed over, whether an earlier run or
    // the application wrote it.
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        var page = await session.ExecuteAsync( new SimpleStatement(
                "SELECT id, first_name, last_name, full_name, WRITETIME(first_name) AS first_time, WRITETIME(last_name) AS last_time FROM app.person" )
            .SetAutoPage( false ).SetPageSize( BatchSize ).SetPagingState( _position ) );

        var rows = page.Where( row => row.GetValue<string>( "full_name" ) == null ).ToArray();
        await Task.WhenAll( rows.Select( CopyAsync ) );

        _position = page.PagingState;
        _done = _position == null;

        await probe.BatchDoneAsync( rows.Length );
    }

    // The copy is as old as the values it was made of. Whatever the application writes in the
    // meantime is newer and wins, without a check.
    private Task CopyAsync( Row row ) => session.ExecuteAsync( new SimpleStatement(
        "UPDATE app.person USING TIMESTAMP ? SET full_name = ? WHERE id = ?",
        Math.Max( row.GetValue<long>( "first_time" ), row.GetValue<long>( "last_time" ) ),
        $"{row.GetValue<string>( "first_name" )} {row.GetValue<string>( "last_name" )}",
        row.GetValue<int>( "id" ) ) );

    public Task<bool> StopAsync( CancellationToken cancellationToken = default ) => Task.FromResult( _done );
}

// Counts the batches, and lets a test act between two of them.
public class BackfillProbe
{
    public int Batches { get; private set; }
    public int Rows { get; private set; }
    public Func<int, Task> AfterBatch { get; set; }

    public Task BatchDoneAsync( int rows )
    {
        Rows += rows;
        return AfterBatch?.Invoke( ++Batches ) ?? Task.CompletedTask;
    }
}

#endif
