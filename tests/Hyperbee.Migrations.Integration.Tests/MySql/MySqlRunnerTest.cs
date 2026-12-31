using Hyperbee.Migrations.Providers.MySql.Squash;

namespace Hyperbee.Migrations.Integration.Tests.MySql;

#if INTEGRATIONS

[TestClass]
// LocalOnly (ADR-0031): builds a Docker image.
[TestCategory( "LocalOnly" )]
public class MySqlRunnerTest
{
    [TestMethod]
    public async Task The_runner_image_applies_the_sample_once() =>
        await RunnerImage.AssertAppliesTheSampleOnceAsync( "MySql", ( await new MySqlEphemeralProvisioner().ProvisionAsync( new Dictionary<string, string>(), default ) ).ConnectionString );
}

#endif
