using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.DynamoDB.Squash;

/// <summary>
/// DynamoDB topology signature (ADR-0019). DynamoDB is a managed service with no version to
/// choose, so there is nothing that could make a squash fit one environment and not another.
/// </summary>
public sealed record DynamoDBTopologySignature : ITopologySignature
{
    public const string ProviderIdValue = "dynamodb";

    public int SchemaVersion => 1;

    public string ProviderId => ProviderIdValue;

    public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string>();

    public bool IsCompatibleWith( ITopologySignature other, out string reason )
    {
        reason = other is DynamoDBTopologySignature
            ? null
            : $"signature is `{other?.ProviderId ?? "<null>"}`, not `{ProviderIdValue}`";

        return reason == null;
    }
}
