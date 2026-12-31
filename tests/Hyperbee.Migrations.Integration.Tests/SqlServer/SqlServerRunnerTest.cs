using Hyperbee.Migrations.Integration.Tests.SqlServer.Resources;

namespace Hyperbee.Migrations.Integration.Tests.SqlServer;

#if INTEGRATIONS

[TestClass]
// LocalOnly (ADR-0031): builds a Docker image.
[TestCategory( "LocalOnly" )]
public class SqlServerRunnerTest
{
    [TestMethod]
    public async Task The_runner_image_applies_the_sample_once() =>
        await RunnerImage.AssertAppliesTheSampleOnceAsync( "SqlServer", ( await SqlServerTestDatabase.CreateAsync() ).ConnectionString );
}

#endif
