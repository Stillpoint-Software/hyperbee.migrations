using Hyperbee.Migrations.Integration.Tests.SqlServer.Resources;
using Hyperbee.Migrations.Providers.SqlServer;
using Hyperbee.Migrations.Tests.LongRun;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

[TestClass]
// Gating (ADR-0031): the shared SQL Server container, no image build.
[TestCategory( "Gating" )]
public class SqlServerLongRunTests : LongRunTests
{
    private static SqlServerTestDatabase _database;

    [ClassInitialize]
    public static async Task ClassSetup( TestContext context ) => _database = await SqlServerTestDatabase.CreateAsync();

    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSqlServerConnection( _database.ConnectionString );
        services.AddSqlServerMigrations( options =>
        {
            options.SchemaName = run;
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}

#endif
