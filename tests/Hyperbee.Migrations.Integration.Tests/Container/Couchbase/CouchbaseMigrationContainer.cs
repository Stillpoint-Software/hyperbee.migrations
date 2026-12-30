using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;
using DotNet.Testcontainers.Containers;
using DotNet.Testcontainers.Images;
using Testcontainers.Couchbase;

namespace Hyperbee.Migrations.Integration.Tests.Container.Couchbase;

public class CouchbaseMigrationContainer
{
    public static async Task<IFutureDockerImage> BuildMigrationImageAsync()
    {
        var location = CommonDirectoryPath.GetSolutionDirectory( "../../" );
        var image = new ImageFromDockerfileBuilder()
            .WithDeleteIfExists( true )
            .WithCleanUp( true )
            .WithName( "couchbase-db-migrations" )
            .WithDockerfile( "runners/Hyperbee.MigrationRunner.Couchbase/Dockerfile" )
            .WithDockerfileDirectory( location.DirectoryPath )
            .Build();

        await image.CreateAsync( CancellationToken.None )
            .ConfigureAwait( false );

        return image;
    }

    public static async Task<IContainer> BuildMigrationsAsync( string connectionString, INetwork network, IFutureDockerImage image = null, bool locking = true )
    {
        image ??= await BuildMigrationImageAsync();

        return new ContainerBuilder( image )
            .WithCleanUp( true )
            .WithNetwork( network )
            .WithEnvironment( "Couchbase__ConnectionString", connectionString )
            .WithEnvironment( "Couchbase__UserName", CouchbaseBuilder.DefaultUsername )
            .WithEnvironment( "Couchbase__Password", CouchbaseBuilder.DefaultPassword )
            .WithEnvironment( "Migrations__FromPaths__0", "./Hyperbee.Migrations.Couchbase.Samples.dll" )
            .WithEnvironment( "Migrations__Lock__Enabled", locking ? "true" : "false" )
            .WithEnvironment( "Migrations__ClusterReadyTimeout", "00:02:00" ) // 2 minute timeout for testing
            .WithCreateParameterModifier( p => p.HostConfig.LogConfig = new Docker.DotNet.Models.LogConfig
            {
                Type = "json-file"
            } )
            .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer()
                .UntilMessageIsLogged( "Application is shutting down", o => o.WithMode( WaitStrategyMode.OneShot ).WithTimeout( TimeSpan.FromMinutes( 10 ) ) ) )
            .Build();
    }

    public static async Task RunMigrationsAsync( string connectionString, INetwork network )
    {
        var migrationContainer = await BuildMigrationsAsync( connectionString, network );

        await migrationContainer.StartAsync( CancellationToken.None )
            .ConfigureAwait( false );
    }
    public class WaitUntilExited : IWaitUntil
    {
        public async Task<bool> UntilAsync( IContainer container )
        {
            await Task.CompletedTask;
            return container.State == TestcontainersStates.Exited;
        }
    }
}
