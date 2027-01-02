using Hyperbee.Migrations.Integration.Tests.SqlServer.Resources;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Providers.SqlServer;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Full runs: the registration an application writes, the real runner, a real server.
[TestClass]
// Gating (ADR-0031): the shared SQL Server container, no image build.
[TestCategory( "Gating" )]
public class SqlServerRunnerIntegrationTests
{
    private static Task RunAsync( IServiceProvider host, CancellationToken cancellationToken = default ) =>
        host.GetRequiredService<SqlServerMigrationRunner>().RunAsync( cancellationToken );

    [TestMethod]
    public async Task First_run_applies_every_migration_and_the_second_applies_none()
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        Type[] migrations = [typeof( SeedWidgets ), typeof( CreateWidgets ), typeof( InsertFromCode )];

        for ( var run = 1; run <= 2; run++ )
        {
            await using var host = database.Host( migrations: migrations );
            await RunAsync( host );

            Assert.AreEqual( 3, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM widget WHERE name = 'seed'" ), $"GO 3, run {run}" );
            Assert.AreEqual( 1, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM widget_names WHERE name = 'from code'" ), $"run {run}" );
            Assert.AreEqual( 1, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM sys.indexes WHERE name = 'ix_widget_name'" ), "a .pql file runs too" );
            Assert.AreEqual( 3, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM migration.ledger WHERE kind = 0 AND checksum IS NOT NULL" ) );
            Assert.AreEqual( 0, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM migration.ledger_lock" ), "the lock is released" );
        }
    }

    [TestMethod]
    public async Task Down_runs_the_inverse_and_removes_the_ledger_row()
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        await using ( var up = database.Host( migrations: [typeof( CreateWidgets ), typeof( SeedWidgets )] ) )
            await RunAsync( up );

        await using var down = database.Host( options =>
        {
            options.Direction = Direction.Down;
            options.ToVersion = 2000;
        }, migrations: [typeof( CreateWidgets ), typeof( SeedWidgets )] );
        await RunAsync( down );

        Assert.AreEqual( 0, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM widget" ) );
        Assert.AreEqual( 1, await database.LedgerCountAsync() );
    }

    // In the second case the server has already rolled the transaction back when the runner
    // does, which must not replace the script's own error.
    [TestMethod]
    [DataRow( typeof( BrokenScript ), "no_such_table" )]
    [DataRow( typeof( ServerSideRollback ), "Conversion failed" )]
    public async Task A_failed_script_rolls_back_and_reports_its_own_error( Type migration, string message )
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        var log = new SqlServerTestLog();
        await using var host = database.Host( log: log, migrations: migration );

        var thrown = await Assert.ThrowsAsync<Exception>( () => RunAsync( host ) );

        var error = thrown as SqlException ?? thrown.InnerException as SqlException;
        Assert.IsNotNull( error, thrown.ToString() );
        StringAssert.Contains( error.Message, message );
        Assert.IsFalse( await database.TableExistsAsync( "dbo.half_done" ), "the first batch must roll back" );
        Assert.AreEqual( 0, await database.LedgerCountAsync(), "no ledger row and no sentinel" );
        Assert.AreEqual( 0, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM migration.ledger_lock" ) );
        Assert.IsTrue( log.Any( x => x.Contains( "batch at line 3" ) ), "the log says where the failing batch starts" );
    }

    // SqlClient runs a command outside any transaction once its transaction has ended, so
    // without a check the rest of the script and the ledger row would commit by themselves.
    [TestMethod]
    [DataRow( typeof( RollsBackItself ), false )]
    [DataRow( typeof( CommitsItself ), true )]
    [DataRow( typeof( IgnoresAFailedScript ), false )]
    public async Task A_migration_whose_transaction_ended_early_fails_and_is_not_recorded( Type migration, bool committed )
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        await using var host = database.Host( migrations: migration );

        var thrown = await Assert.ThrowsAsync<Exception>( () => RunAsync( host ) );

        StringAssert.Contains( thrown.ToString(), "transaction has already ended" );
        Assert.AreEqual( committed, await database.TableExistsAsync( "dbo.half_done" ) );
        Assert.IsFalse( await database.TableExistsAsync( "dbo.after_the_end" ), "later batches must not run" );
        Assert.AreEqual( 0, await database.LedgerCountAsync() );
        Assert.AreEqual( 0, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM migration.ledger_lock" ) );
    }

    [TestMethod]
    public async Task A_run_that_is_canceled_during_a_script_rolls_back_and_returns()
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        var log = new SqlServerTestLog();
        await using var provider = database.Host( log: log, migrations: typeof( SlowScript ) );

        using var shutdown = new CancellationTokenSource( TimeSpan.FromMinutes( 2 ) ); // only a limit, so a stuck run ends
        var run = RunAsync( provider, shutdown.Token );

        // The time to reach the script depends on the machine, so wait until the server runs its WAITFOR.
        while ( !run.IsCompleted && await database.ScalarAsync<int>( "SELECT COUNT(*) FROM sys.dm_exec_requests WHERE database_id = DB_ID() AND wait_type = 'WAITFOR'" ) == 0 )
            await Task.Delay( 50 );

        Assert.IsFalse( run.IsCompleted, "the script must be running when the run is canceled" );
        await shutdown.CancelAsync();
        await run;

        Assert.IsFalse( await database.TableExistsAsync( "dbo.slow" ) );
        Assert.AreEqual( 0, await database.LedgerCountAsync() );
        Assert.AreEqual( 0, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM migration.ledger_lock" ) );
        Assert.IsFalse( log.Any( message => message.Contains( "Error executing the batch" ) ) );
    }

    [TestMethod]
    public async Task A_script_may_use_a_balanced_transaction_of_its_own()
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        await using var host = database.Host( migrations: typeof( NestedTransaction ) );

        await RunAsync( host );

        Assert.IsTrue( await database.TableExistsAsync( "dbo.nested" ) );
        Assert.AreEqual( 1, await database.LedgerCountAsync() );
    }

    [TestMethod]
    public async Task A_squash_is_recorded_without_running_where_its_range_is_applied()
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        await using ( var before = database.Host( migrations: [typeof( CreateWidgets ), typeof( SeedWidgets )] ) )
            await RunAsync( before );

        await using ( var squash = database.Host( migrations: [typeof( CreateWidgets ), typeof( SeedWidgets ), typeof( SquashedWidgets )] ) )
            await RunAsync( squash );

        Assert.AreEqual( 2, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM migration.ledger_replaces" ) );
        Assert.AreEqual( 1, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM migration.ledger WHERE kind = 1" ) );
    }

    [TestMethod]
    public async Task Runners_that_start_together_apply_each_migration_once()
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        var hosts = Enumerable.Range( 0, 6 ).Select( _ => database.Host( migrations: [typeof( CreateWidgets ), typeof( SeedWidgets )] ) ).ToArray();

        // A runner that does not get the lock skips its run.
        await Task.WhenAll( hosts.Select( host => Task.Run( () => RunAsync( host ) ) ) );

        Assert.AreEqual( 3, await database.ScalarAsync<int>( "SELECT COUNT(*) FROM widget" ) );
        Assert.AreEqual( 2, await database.LedgerCountAsync() );

        foreach ( var host in hosts )
            await host.DisposeAsync();
    }

    // The other provider is SQLite because it needs no container of its own.
    [TestMethod]
    public async Task Beside_another_provider_each_ledger_is_independent()
    {
        var database = await SqlServerTestDatabase.CreateAsync();
        var file = Path.Combine( Path.GetTempPath(), $"hyperbee-beside-{Guid.NewGuid():N}.db" );

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging();
        services.AddSqlServerConnection( database.ConnectionString );
        services.AddSqliteConnection( $"Data Source={file};Pooling=False" );
        services.AddSqlServerMigrations( options => options.Profiles = ["beside-sqlite"] );
        services.AddSqliteMigrations( options => options.Profiles = ["beside-sqlserver"] );
        await using var host = services.BuildServiceProvider();

        try
        {
            var thrown = Assert.ThrowsExactly<InvalidOperationException>( () => host.GetRequiredService<MigrationRunner>() );
            StringAssert.Contains( thrown.Message, "SqlServer" );

            var store = host.GetRequiredService<SqlServerRecordStore>();
            await store.InitializeAsync();
            await store.WriteAsync( "only.here" );
            await host.GetRequiredService<SqliteMigrationRunner>().RunAsync( new CancellationToken( false ) );

            await using var connection = await host.GetRequiredService<SqliteConnectionFactory>().OpenConnectionAsync();
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM migration_ledger WHERE record_id = 'only.here'";
            Assert.AreEqual( 0L, await command.ExecuteScalarAsync() );
            Assert.IsTrue( await store.ExistsAsync( "only.here" ) );
        }
        finally
        {
            File.Delete( file );
        }
    }
}

#endif
