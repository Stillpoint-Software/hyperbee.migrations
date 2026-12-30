using Hyperbee.Migrations.Providers.MySql.Resources;
using MySqlConnector;

namespace Hyperbee.Migrations.Integration.Tests.MySql.Resources;

#if INTEGRATIONS

// Replaces two columns with one on a table that is too large to change in one statement:
// 7000 adds the column, 8000 fills it in batches, 9000 drops the old ones.

[Migration( 7000, null, null, true, MySqlFixture.Profile )]
public class AddFullName( MySqlResourceRunner<AddFullName> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 8000, null, null, true, MySqlFixture.Profile )]
public class BackfillFullName( MySqlDataSource dataSource, BackfillProbe probe ) : Migration, IContinuousMigration
{
    public const int BatchSize = 250;

    private long _position;
    private long? _lastId;

    // Rows that arrive after this point are filled by the trigger.
    public async Task<bool> StartAsync( CancellationToken cancellationToken = default )
    {
        if ( _lastId == null )
        {
            await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );
            await using var command = new MySqlCommand( "SELECT COALESCE(MAX(id), 0) FROM person", connection );
            _lastId = Convert.ToInt64( await command.ExecuteScalarAsync( cancellationToken ) );
        }

        return true;
    }

    // One batch, which commits by itself. It walks the primary key, so every batch costs the
    // same, and skips rows that have a value, so a second run does not repeat work.
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await dataSource.OpenConnectionAsync( cancellationToken );
        await using var command = new MySqlCommand(
            """
            UPDATE person SET full_name = CONCAT(first_name, ' ', last_name)
            WHERE id > @position AND id <= @position + @size AND full_name IS NULL
            """, connection );
        command.Parameters.AddWithValue( "@position", _position );
        command.Parameters.AddWithValue( "@size", BatchSize );

        var rows = await command.ExecuteNonQueryAsync( cancellationToken );
        _position += BatchSize;

        await probe.BatchDoneAsync( rows );
    }

    public Task<bool> StopAsync( CancellationToken cancellationToken = default ) => Task.FromResult( _position >= _lastId );
}

[Migration( 9000, null, null, true, MySqlFixture.Profile )]
public class DropOldNames( MySqlResourceRunner<DropOldNames> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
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
