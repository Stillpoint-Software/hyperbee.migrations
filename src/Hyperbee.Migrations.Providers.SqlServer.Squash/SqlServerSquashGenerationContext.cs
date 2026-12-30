using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>What the SQL Server strategy and verifier need for one squash.</summary>
/// <param name="SquashName">The name of the squash.</param>
/// <param name="SquashVersion">The last version it replaces.</param>
/// <param name="Topology">The server that the squash is for.</param>
/// <param name="CaptureSnapshotAsync">Applies the migrations through a version to an empty database, and reads its schema.</param>
/// <param name="CaptureFromGeneratedAsync">Applies the migrations before the range and then the squash to an empty database, and reads its schema.</param>
public sealed record SqlServerSquashGenerationContext(
    string SquashName,
    long SquashVersion,
    SqlServerTopologySignature Topology,
    Func<long, CancellationToken, Task<SqlServerSchemaSnapshot>> CaptureSnapshotAsync,
    Func<SquashGenerationResult.Generated, CancellationToken, Task<SqlServerSchemaSnapshot>> CaptureFromGeneratedAsync ) : ISquashGenerationContext
{
    public string ProviderId => SqlServerTopologySignature.ProviderIdValue;
}
