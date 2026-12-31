using Hyperbee.Migrations.Integration.Tests.Container.SqlServer;
using Hyperbee.Migrations.Providers.SqlServer;
using Hyperbee.Migrations.Providers.SqlServer.Resources;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

// The namespace matches the Resources folder on purpose: ResourceHelper looks a script up
// as {migration namespace}.{version}-{name}.*, which is then exactly the logical name that
// MSBuild gives Resources\{version}-{name}\*.
namespace Hyperbee.Migrations.Integration.Tests.SqlServer.Resources;

#if INTEGRATIONS

// A database of its own in the shared container. Nothing drops it: that is slow, and the
// container takes it along.
public sealed class SqlServerTestDatabase
{
    private readonly string _name = $"test_{Guid.NewGuid():N}";

    public string ConnectionString { get; private init; }

    private SqlServerTestDatabase()
    {
        ConnectionString = new SqlConnectionStringBuilder( SqlServerTestContainer.ConnectionString ) { InitialCatalog = _name }.ConnectionString;
    }

    // A database that something else created.
    public static SqlServerTestDatabase At( string connectionString ) => new() { ConnectionString = connectionString };

    public static async Task<SqlServerTestDatabase> CreateAsync()
    {
        var database = new SqlServerTestDatabase();
        await ExecuteAsync( SqlServerTestContainer.ConnectionString, $"CREATE DATABASE [{database._name}]" );
        return database;
    }

    public ServiceProvider Host( Action<SqlServerMigrationOptions> configure = null, ILoggerProvider log = null, params Type[] migrations )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        services.AddLogging( logging =>
        {
            if ( log != null )
                logging.AddProvider( log );
        } );
        services.AddSqlServerConnection( ConnectionString );
        services.AddSqlServerMigrations( options =>
        {
            options.Assemblies.Add( new MigrationSet( migrations ) );
            options.Profiles.Add( Profile );
            configure?.Invoke( options );
        } );

        return services.BuildServiceProvider();
    }

    // Every fixture carries it, because other tests run each migration in this assembly
    // that has no profile.
    public const string Profile = "sqlserver-runner";

    public async Task<T> ScalarAsync<T>( string sql )
    {
        await using var connection = new SqlConnection( ConnectionString );
        await connection.OpenAsync();
        await using var command = new SqlCommand( sql, connection );
        return await command.ExecuteScalarAsync() is T value ? value : default;
    }

    public Task ExecuteAsync( string sql ) => ExecuteAsync( ConnectionString, sql );

    public async Task<bool> TableExistsAsync( string name ) =>
        await ScalarAsync<int>( $"SELECT COUNT(OBJECT_ID('{name}', 'U'))" ) == 1;

    public Task<int> LedgerCountAsync( string schema = "migration" ) => ScalarAsync<int>( $"SELECT COUNT(*) FROM {schema}.ledger" );

    private static async Task ExecuteAsync( string connectionString, string sql )
    {
        await using var connection = new SqlConnection( connectionString );
        await connection.OpenAsync();
        await using var command = new SqlCommand( sql, connection );
        await command.ExecuteNonQueryAsync();
    }

    // Limits discovery to the migrations a test names.
    private sealed class MigrationSet( Type[] types ) : System.Reflection.Assembly
    {
        public override Type[] GetTypes() => types;
    }
}

[Migration( 1000, null, null, true, SqlServerTestDatabase.Profile )]
public class CreateWidgets( SqlServerResourceRunner<CreateWidgets> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 2000, null, null, true, SqlServerTestDatabase.Profile )]
public class SeedWidgets( SqlServerResourceRunner<SeedWidgets> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.SqlFromAsync( "seed.sql", TimeSpan.FromMilliseconds( 500 ), cancellationToken );

    public override Task DownAsync( CancellationToken cancellationToken = default ) =>
        runner.SqlFromAsync( "down.sql", cancellationToken );
}

[Migration( 3000, null, null, true, SqlServerTestDatabase.Profile )]
public class BrokenScript( SqlServerResourceRunner<BrokenScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 3100, null, null, true, SqlServerTestDatabase.Profile )]
public class ServerSideRollback( SqlServerResourceRunner<ServerSideRollback> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 3200, null, null, true, SqlServerTestDatabase.Profile )]
public class RollsBackItself( SqlServerResourceRunner<RollsBackItself> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 3300, null, null, true, SqlServerTestDatabase.Profile )]
public class CommitsItself( SqlServerResourceRunner<CommitsItself> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 3400, null, null, true, SqlServerTestDatabase.Profile )]
public class NestedTransaction( SqlServerResourceRunner<NestedTransaction> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( cancellationToken );
}

[Migration( 3600, null, null, true, SqlServerTestDatabase.Profile )]
public class SlowScript( SqlServerResourceRunner<SlowScript> runner ) : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        runner.AllSqlFromAsync( TimeSpan.Zero, cancellationToken );
}

[Migration( 3500, null, null, true, SqlServerTestDatabase.Profile )]
public class IgnoresAFailedScript( SqlServerResourceRunner<ServerSideRollback> runner ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        try
        {
            await runner.AllSqlFromAsync( cancellationToken );
        }
        catch ( SqlException )
        {
            // The server has rolled the transaction back by now.
        }
    }
}

[Migration( 4000, null, null, true, SqlServerTestDatabase.Profile )]
public class InsertFromCode( SqlServerConnectionFactory connections ) : Migration
{
    public override async Task UpAsync( CancellationToken cancellationToken = default )
    {
        await using var connection = await connections.OpenConnectionAsync( cancellationToken );
        await using var command = new SqlCommand( "INSERT INTO widget (name) VALUES (@name)", connection );
        command.Parameters.AddWithValue( "@name", "from code" );
        await command.ExecuteNonQueryAsync( cancellationToken );
    }
}

[Migration( 5000, null, null, true, SqlServerTestDatabase.Profile, Replaces = new long[] { 1000, 2000 } )]
public class SquashedWidgets : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) =>
        throw new InvalidOperationException( "must not run where 1000 and 2000 are applied" );
}

public sealed class SqlServerTestLog : List<string>, ILoggerProvider, ILogger
{
    public ILogger CreateLogger( string categoryName ) => this;
    public IDisposable BeginScope<TState>( TState state ) => null;
    public bool IsEnabled( LogLevel logLevel ) => true;
    public void Log<TState>( LogLevel logLevel, EventId eventId, TState state, Exception exception, Func<TState, Exception, string> formatter )
    {
        lock ( this )
            Add( $"{logLevel}: {formatter( state, exception )}" );
    }
    public void Dispose() { }
}

#endif
