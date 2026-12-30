using Hyperbee.Migrations.Providers.Cassandra.Squash;

namespace Hyperbee.Migrations.Integration.Tests.Cassandra;

#if INTEGRATIONS

[TestClass]
// LocalOnly (ADR-0031): builds a Docker image.
[TestCategory( "LocalOnly" )]
public class CassandraRunnerTest
{
    [TestMethod]
    public async Task The_runner_image_applies_the_sample_once() =>
        await RunnerImage.AssertAppliesTheSampleOnceAsync( "Cassandra", ( await new CassandraEphemeralProvisioner().ProvisionAsync( null, default ) ).ConnectionString );
}

#endif
