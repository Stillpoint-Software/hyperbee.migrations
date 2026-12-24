using System.Reflection;
using FluentAssertions;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Tests.Providers.Sqlite.Resources;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.Sqlite;

// End to end: the service registration an application writes, the real runner, the real
// engine, a real file. SqliteRecordStoreTests and SqliteTransactionScopeTests cover the
// parts; these cover the assembly of them, which is where an application starts.
[TestClass]
public class SqliteRunnerTests
{
    // Limits discovery to the migrations a test names.
    private sealed class MigrationSet( params Type[] types ) : Assembly
    {
        public override Type[] GetTypes() => types;
    }

    private static ServiceProvider Host(
        SqliteTempDatabase database,
        MigrationProbe probe,
        Action<SqliteMigrationOptions> configure = null,
        params Type[] migrations )
    {
        // One second is long enough for a healthy run and keeps a blocked one short.
        return Host( new SqliteConnectionFactory( $"Data Source={database.Path};Default Timeout=1" ), probe, configure, migrations );
    }

    private static ServiceProvider Host(
        SqliteConnectionFactory connections,
        MigrationProbe probe,
        Action<SqliteMigrationOptions> configure,
        params Type[] migrations )
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddSingleton( probe );
        services.AddSingleton( connections );
        services.AddSqliteMigrations( options =>
        {
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( MigrationProbe.Profile );
            configure?.Invoke( options );
        } );

        return services.BuildServiceProvider();
    }

    private static Task RunAsync( IServiceProvider host, CancellationToken cancellationToken = default ) =>
        host.GetRequiredService<SqliteMigrationRunner>().RunAsync( cancellationToken );

    private static long LedgerCount( SqliteTempDatabase database ) =>
        database.ScalarCount( "SELECT count(*) FROM migration_ledger" );

    private static long LockCount( SqliteTempDatabase database ) =>
        database.ScalarCount( "SELECT count(*) FROM migration_ledger_lock" );

    private static long TableCount( SqliteTempDatabase database, string name ) =>
        database.ScalarCount( $"SELECT count(*) FROM sqlite_master WHERE name = '{name}'" );

    // ---- running -----------------------------------------------------------

    [TestMethod]
    public async Task FirstRun_AppliesEveryMigration_AndReleasesTheLock()
    {
        using var database = new SqliteTempDatabase();
        var probe = new MigrationProbe();
        await using var host = Host( database, probe, null, typeof( SeedWidgets ), typeof( CreateWidgets ) );

        await RunAsync( host );

        probe.Ran.Should().Equal( "up 1000", "up 2000" );
        TableCount( database, "ix_widget_name" ).Should().Be( 1, "AllSqlFromAsync runs .pql as well as .sql" );
        database.ScalarCount( "SELECT count(*) FROM widget" ).Should().Be( 2, "SqlFromAsync runs only the files it is given" );
        database.ScalarCount( "SELECT count(*) FROM migration_ledger WHERE checksum IS NOT NULL AND kind = 0" ).Should().Be( 2 );
        LockCount( database ).Should().Be( 0 );
    }

    [TestMethod]
    public async Task SecondRun_FromANewHost_AppliesNothing()
    {
        using var database = new SqliteTempDatabase();
        await using ( var first = Host( database, new MigrationProbe(), null, typeof( CreateWidgets ), typeof( SeedWidgets ) ) )
            await RunAsync( first );

        var probe = new MigrationProbe();
        await using var second = Host( database, probe, null, typeof( CreateWidgets ), typeof( SeedWidgets ) );
        await RunAsync( second );

        probe.Ran.Should().BeEmpty();
        LedgerCount( database ).Should().Be( 2 );
        LockCount( database ).Should().Be( 0, "the second run took the lock too" );
    }

    [TestMethod]
    public async Task ToVersion_StopsAfterThatMigration()
    {
        using var database = new SqliteTempDatabase();
        var probe = new MigrationProbe();
        await using var host = Host( database, probe, o => o.ToVersion = 1000, typeof( CreateWidgets ), typeof( SeedWidgets ) );

        await RunAsync( host );

        probe.Ran.Should().Equal( "up 1000" );
        LedgerCount( database ).Should().Be( 1 );
    }

    [TestMethod]
    public async Task Down_RunsTheInverse_AndRemovesTheLedgerRow()
    {
        using var database = new SqliteTempDatabase();
        await using ( var up = Host( database, new MigrationProbe(), null, typeof( CreateWidgets ), typeof( SeedWidgets ) ) )
            await RunAsync( up );

        var probe = new MigrationProbe();
        await using var down = Host( database, probe, o =>
        {
            o.Direction = Direction.Down;
            o.ToVersion = 2000;
        }, typeof( CreateWidgets ), typeof( SeedWidgets ) );
        await RunAsync( down );

        probe.Ran.Should().Equal( "down 2000" );
        database.ScalarCount( "SELECT count(*) FROM widget" ).Should().Be( 0 );
        database.ScalarCount( "SELECT count(*) FROM migration_ledger WHERE record_id LIKE 'record.2000.%'" ).Should().Be( 0 );
        LedgerCount( database ).Should().Be( 1 );
    }

    // The runner holds a transaction open around every journaled body. If that
    // transaction takes SQLite's single write lock before the body needs it, a code
    // migration writing on its own connection waits for a lock its own runner holds,
    // and fails with "database is locked" when the timeout ends.
    [TestMethod]
    public async Task CodeMigration_CanWriteOnItsOwnConnection()
    {
        using var database = new SqliteTempDatabase();
        var probe = new MigrationProbe();
        await using var host = Host( database, probe, null, typeof( CreateWidgets ), typeof( InsertFromCode ) );

        await RunAsync( host );

        probe.Ran.Should().Equal( "up 1000", "up 4000" );
        database.ScalarCount( "SELECT count(*) FROM widget WHERE name = 'from code'" ).Should().Be( 1 );
        LedgerCount( database ).Should().Be( 2 );
    }

    [TestMethod]
    public async Task CronMigration_RunsWhenDue_AndNotAgainBeforeItsNextOccurrence()
    {
        using var database = new SqliteTempDatabase();
        var probe = new MigrationProbe();
        await using var host = Host( database, probe, null, typeof( YearlyWidgets ) );

        await RunAsync( host );
        await RunAsync( host );

        probe.Ran.Should().Equal( "up 6000" );
        LedgerCount( database ).Should().Be( 1 );
    }

    [TestMethod]
    public async Task Squash_IsRecordedWithoutRunning_WhenEverythingItReplacesIsApplied()
    {
        using var database = new SqliteTempDatabase();
        await using ( var before = Host( database, new MigrationProbe(), null, typeof( CreateWidgets ), typeof( SeedWidgets ) ) )
            await RunAsync( before );

        var probe = new MigrationProbe();
        await using var after = Host( database, probe, null, typeof( CreateWidgets ), typeof( SeedWidgets ), typeof( SquashedWidgets ) );
        await RunAsync( after );

        probe.Ran.Should().BeEmpty();
        database.ScalarCount( "SELECT count(*) FROM migration_ledger WHERE kind = 1" ).Should().Be( 1 );
        database.ScalarCount( "SELECT count(*) FROM migration_ledger_replaces WHERE version IN (1000, 2000)" ).Should().Be( 2 );
    }

    // ---- failing -----------------------------------------------------------

    [TestMethod]
    public async Task FailedMigration_RollsBackWhole_KeepsEarlierOnes_AndReleasesTheLock()
    {
        using var database = new SqliteTempDatabase();
        await using var host = Host( database, new MigrationProbe(), null, typeof( CreateWidgets ), typeof( BrokenScript ) );

        await FluentActions.Awaiting( () => RunAsync( host ) ).Should().ThrowAsync<SqliteException>().WithMessage( "*no_such_table*" );

        TableCount( database, "widget" ).Should().Be( 1 );
        TableCount( database, "half_done" ).Should().Be( 0 );
        database.ScalarCount( "SELECT count(*) FROM widget" ).Should().Be( 0 );
        LedgerCount( database ).Should().Be( 1 );
        LockCount( database ).Should().Be( 0, "a failed run must not block the next one" );
    }

    [TestMethod]
    public async Task MissingResource_NamesTheFile_AndRecordsNothing()
    {
        using var database = new SqliteTempDatabase();
        await using var host = Host( database, new MigrationProbe(), null, typeof( MissingScript ) );

        await FluentActions.Awaiting( () => RunAsync( host ) ).Should().ThrowAsync<FileNotFoundException>().WithMessage( "*nowhere.sql*" );

        LedgerCount( database ).Should().Be( 0 );
    }

    [TestMethod]
    public async Task CanceledMigration_RollsBack_AndTheNextRunAppliesIt()
    {
        using var database = new SqliteTempDatabase();
        using var cancellation = new CancellationTokenSource();
        var interrupted = new MigrationProbe
        {
            InsideBody = token =>
            {
                cancellation.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            }
        };

        await using ( var host = Host( database, interrupted, null, typeof( CreateWidgets ) ) )
            await RunAsync( host, cancellation.Token ); // the runner logs a cancellation, it does not throw

        interrupted.Ran.Should().Equal( "up 1000" );
        TableCount( database, "widget" ).Should().Be( 0 );
        LedgerCount( database ).Should().Be( 0 );
        LockCount( database ).Should().Be( 0 );

        await using var next = Host( database, new MigrationProbe(), null, typeof( CreateWidgets ) );
        await RunAsync( next );

        TableCount( database, "widget" ).Should().Be( 1 );
        LedgerCount( database ).Should().Be( 1 );
    }

    // ---- competing ---------------------------------------------------------

    [TestMethod]
    public async Task ASecondRunner_SkipsWhileTheFirstIsInsideAMigration()
    {
        using var database = new SqliteTempDatabase();
        var entered = new TaskCompletionSource( TaskCreationOptions.RunContinuationsAsynchronously );
        var finish = new TaskCompletionSource( TaskCreationOptions.RunContinuationsAsynchronously );
        var firstProbe = new MigrationProbe
        {
            InsideBody = _ =>
            {
                entered.TrySetResult();
                return finish.Task;
            }
        };
        var secondProbe = new MigrationProbe();

        await using var first = Host( database, firstProbe, null, typeof( CreateWidgets ) );
        await using var second = Host( database, secondProbe, null, typeof( CreateWidgets ) );

        var running = RunAsync( first );
        try
        {
            await entered.Task.WaitAsync( TimeSpan.FromSeconds( 30 ) );
            await RunAsync( second ); // skips; it neither throws nor runs a body
            secondProbe.Ran.Should().BeEmpty();
        }
        finally
        {
            finish.TrySetResult();
        }

        await running;

        firstProbe.Ran.Should().Equal( "up 1000" );
        LedgerCount( database ).Should().Be( 1 );
        LockCount( database ).Should().Be( 0 );
    }

    [TestMethod]
    public async Task LockingDisabled_RunsPastALiveLock()
    {
        using var database = new SqliteTempDatabase();
        await using var holder = Host( database, new MigrationProbe() );
        var store = holder.GetRequiredService<IMigrationRecordStore>();
        await store.InitializeAsync();
        using var held = await store.CreateLockAsync();

        var blocked = new MigrationProbe();
        await using ( var host = Host( database, blocked, null, typeof( CreateWidgets ) ) )
            await RunAsync( host );
        blocked.Ran.Should().BeEmpty();

        var unlocked = new MigrationProbe();
        await using ( var host = Host( database, unlocked, o => o.LockingEnabled = false, typeof( CreateWidgets ) ) )
            await RunAsync( host );
        unlocked.Ran.Should().Equal( "up 1000" );
    }

    // ---- connections the documentation describes ----------------------------

    private sealed class WalConnectionFactory( string connectionString ) : SqliteConnectionFactory( connectionString )
    {
        public override async Task<SqliteConnection> OpenConnectionAsync( CancellationToken cancellationToken = default )
        {
            var connection = await base.OpenConnectionAsync( cancellationToken );
            await using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;";
            await command.ExecuteNonQueryAsync( cancellationToken );
            return connection;
        }
    }

    [TestMethod]
    public async Task CustomFactory_AppliesItsPragmasToTheRun()
    {
        using var database = new SqliteTempDatabase();
        var connections = new WalConnectionFactory( $"Data Source={database.Path};Default Timeout=1" );
        await using var host = Host( connections, new MigrationProbe(), null, typeof( CreateWidgets ), typeof( InsertFromCode ) );

        await RunAsync( host );

        LedgerCount( database ).Should().Be( 2 );
        database.ScalarCount( "SELECT journal_mode = 'wal' FROM pragma_journal_mode" ).Should().Be( 1 );
    }

    [TestMethod]
    public async Task SharedCacheMemoryDatabase_WorksWhileOneConnectionStaysOpen()
    {
        var connections = new SqliteConnectionFactory( $"Data Source=file:{Guid.NewGuid():N}?mode=memory&cache=shared;Default Timeout=1" );
        await using var keepAlive = await connections.OpenConnectionAsync();
        var probe = new MigrationProbe();
        await using var host = Host( connections, probe, null, typeof( CreateWidgets ), typeof( SeedWidgets ) );

        await RunAsync( host );
        await RunAsync( host );

        probe.Ran.Should().Equal( "up 1000", "up 2000" );
    }

    // docs/site/sqlite.md warns about this. The first row is the hazard: the engine this
    // driver bundles enforces foreign keys by default, so DROP TABLE cascades.
    [TestMethod]
    [DataRow( "", 0 )]
    [DataRow( ";Foreign Keys=False", 1 )]
    public async Task RebuildingAParentTable_KeepsChildRows_OnlyWithForeignKeysOff( string setting, long childrenLeft )
    {
        using var database = new SqliteTempDatabase();
        var connections = new SqliteConnectionFactory( $"Data Source={database.Path};Default Timeout=1{setting}" );
        await using ( var connection = await connections.OpenConnectionAsync() )
        await using ( var command = connection.CreateCommand() )
        {
            command.CommandText =
                "CREATE TABLE parent (id INTEGER PRIMARY KEY);" +
                "CREATE TABLE child (id INTEGER PRIMARY KEY, parent_id INTEGER REFERENCES parent (id) ON DELETE CASCADE);" +
                "INSERT INTO parent (id) VALUES (1); INSERT INTO child (id, parent_id) VALUES (1, 1);";
            await command.ExecuteNonQueryAsync();
        }

        await using var host = Host( connections, new MigrationProbe(), null, typeof( RebuildParent ) );
        await RunAsync( host );

        database.ScalarCount( "SELECT count(*) FROM parent" ).Should().Be( 1 );
        database.ScalarCount( "SELECT count(*) FROM child" ).Should().Be( childrenLeft );
        database.ScalarCount( "SELECT count(*) FROM pragma_foreign_key_check" ).Should().Be( 0 );
    }

    // ---- registration ------------------------------------------------------

    private static ServiceCollection Services( params (string Key, string Value)[] settings )
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder()
            .AddInMemoryCollection( settings.ToDictionary( s => s.Key, s => s.Value ) )
            .Build() );
        return services;
    }

    [TestMethod]
    public void Registration_ResolvesTheTypedRunner_AndTheBaseAliases()
    {
        var services = Services();
        services.AddSqliteConnection( "Data Source=unused.db" );
        services.AddSqliteMigrations( o => o.TableName = "journal" );
        services.AddSqliteMigrations( o => o.TableName = "ignored" ); // a repeat is a no-op
        using var provider = services.BuildServiceProvider();

        var runner = provider.GetRequiredService<SqliteMigrationRunner>();
        provider.GetRequiredService<MigrationRunner>().Should().BeSameAs( runner );
        provider.GetRequiredService<IMigrationRecordStore>().Should().BeOfType<SqliteRecordStore>();

        var options = provider.GetRequiredService<SqliteMigrationOptions>();
        provider.GetRequiredService<MigrationOptions>().Should().BeSameAs( options );
        options.TableName.Should().Be( "journal" );
        options.LockingEnabled.Should().BeTrue();
    }

    [TestMethod]
    public void Registration_WithNoAssemblies_ScansTheCaller()
    {
        var services = Services();
        services.AddSqliteMigrations();
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<SqliteMigrationOptions>().Assemblies
            .Should().Equal( typeof( SqliteRunnerTests ).Assembly );
    }

    [TestMethod]
    public void Registration_ReadsAssembliesFromConfiguration()
    {
        var services = Services(
            ("Migrations:FromAssemblies:0", typeof( SqliteRunnerTests ).Assembly.GetName().Name),
            ("Migrations:FromPaths:0", typeof( Migration ).Assembly.Location) );
        services.AddSqliteMigrations();
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<SqliteMigrationOptions>().Assemblies
            .Should().BeEquivalentTo( [typeof( SqliteRunnerTests ).Assembly, typeof( Migration ).Assembly] );
    }

    [TestMethod]
    public void AddSqliteConnection_KeepsAFactoryTheApplicationRegisteredFirst()
    {
        var custom = new WalConnectionFactory( "Data Source=custom.db" );
        var services = Services();
        services.AddSingleton<SqliteConnectionFactory>( custom );
        services.AddSqliteConnection( "Data Source=default.db" );
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<SqliteConnectionFactory>().Should().BeSameAs( custom );
        FluentActions.Invoking( () => Services().AddSqliteConnection( " " ) ).Should().Throw<ArgumentException>();
    }

    [TestMethod]
    public void WithASecondProvider_TheBaseRunnerThrows_AndTheTypedOneStillResolves()
    {
        var services = Services();
        services.AddSqliteConnection( "Data Source=unused.db" );
        services.AddSqliteMigrations();
        services.AddPostgresMigrations();
        using var provider = services.BuildServiceProvider();

        provider.GetRequiredService<SqliteMigrationRunner>().Should().NotBeNull();
        FluentActions.Invoking( () => provider.GetRequiredService<MigrationRunner>() )
            .Should().Throw<InvalidOperationException>().WithMessage( "*Sqlite, Postgres*" );
    }
}
