using DotNet.Testcontainers.Builders;
using DotNet.Testcontainers.Configurations;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Builds the Docker image of a standalone runner and runs the sample migrations with it.
internal static class RunnerImage
{
    // What the containers call the machine that the database's port is mapped on.
    private const string Host = "host.docker.internal";

    public static async Task AssertAppliesTheSampleOnceAsync( string provider, string connectionString )
    {
        await using var image = new ImageFromDockerfileBuilder()
            .WithName( $"{provider.ToLowerInvariant()}-db-migrations" )
            .WithDockerfile( $"runners/Hyperbee.MigrationRunner.{provider}/Dockerfile" )
            .WithDockerfileDirectory( CommonDirectoryPath.GetSolutionDirectory( "../../" ).DirectoryPath )
            .WithDeleteIfExists( true )
            .WithCleanUp( true )
            .Build();
        await image.CreateAsync();

        foreach ( var expected in new[] { "Executed 3 migrations", "Executed 0 migrations" } )
        {
            await using var runner = new ContainerBuilder( image )
                .WithExtraHost( Host, "host-gateway" )
                .WithEnvironment( $"{provider}__ConnectionString", connectionString.Replace( "127.0.0.1", Host ).Replace( "localhost", Host ) )
                .WithEnvironment( "Migrations__FromPaths__0", $"./Hyperbee.Migrations.{provider}.Samples.dll" )
                .WithWaitStrategy( DotNet.Testcontainers.Builders.Wait.ForUnixContainer().UntilMessageIsLogged( "Executed", wait => wait.WithMode( WaitStrategyMode.OneShot ).WithTimeout( TimeSpan.FromMinutes( 2 ) ) ) )
                .WithCleanUp( true )
                .Build();
            await runner.StartAsync();

            Assert.Contains( expected, ( await runner.GetLogsAsync() ).Stdout );
        }
    }
}

#endif
