using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Cassandra.Squash;

/// <summary>
/// Cassandra topology signature (ADR-0019): the image that the squash was built on. Cassandra
/// and ScyllaDB have different table options, and so do their versions.
/// </summary>
public sealed record CassandraTopologySignature( string Image ) : ITopologySignature
{
    public const string ProviderIdValue = "cassandra";

    public int SchemaVersion => 1;

    public string ProviderId => ProviderIdValue;

    public IReadOnlyDictionary<string, string> Properties { get; } = new Dictionary<string, string> { ["image"] = Image };

    public bool IsCompatibleWith( ITopologySignature other, out string reason )
    {
        reason = other switch
        {
            CassandraTopologySignature signature when signature.Image == Image => null,
            CassandraTopologySignature signature => $"built on `{signature.Image}`, not `{Image}`",
            _ => $"signature is `{other?.ProviderId ?? "<null>"}`, not `{ProviderIdValue}`"
        };

        return reason == null;
    }
}
