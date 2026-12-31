namespace Hyperbee.Migrations.Integration.Tests.DynamoDB;

#if INTEGRATIONS

[TestClass]
// LocalOnly (ADR-0031): builds a Docker image.
[TestCategory( "LocalOnly" )]
public class DynamoDBRunnerTest
{
    [TestMethod]
    public async Task The_runner_image_applies_the_sample_once() =>
        await RunnerImage.AssertAppliesTheSampleOnceAsync( "DynamoDB", await DynamoDBTestDatabase.CreateAsync() );
}

#endif
