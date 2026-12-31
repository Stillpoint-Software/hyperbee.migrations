using Testcontainers.MsSql;

namespace Hyperbee.Migrations.Integration.Tests.Container.SqlServer;

public class SqlServerTestContainer
{
    public static string ConnectionString { get; private set; }

    public static async Task Initialize( TestContext context )
    {
        // The builder's default wait strategy runs a query with sqlcmd until it succeeds.
        var container = new MsSqlBuilder( "mcr.microsoft.com/mssql/server:2022-CU27-ubuntu-22.04" )
            .WithCleanUp( true )
            .Build();

        await container.StartAsync( context.CancellationTokenSource.Token )
            .ConfigureAwait( false );

        ConnectionString = container.GetConnectionString();
    }
}
