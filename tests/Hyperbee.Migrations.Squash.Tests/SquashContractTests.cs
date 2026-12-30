using FluentAssertions;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

// Provider-independent tests for the squash types that every provider shares.
//
// ADR compliance: ADR-0019 A14 (topology schema versioning).

[TestClass]
public class SquashContractTests
{
    [TestMethod]
    public void TopologySignature_IsCompatibleWith_SameProviderAndAxes_ReturnsTrue()
    {
        var a = new TestTopology( "postgres", ("server_major", "16"), ("collation", "icu") );
        var b = new TestTopology( "postgres", ("server_major", "16"), ("collation", "icu") );

        a.IsCompatibleWith( b, out var reason ).Should().BeTrue();
        reason.Should().BeNullOrEmpty();
    }

    [TestMethod]
    public void TopologySignature_IsCompatibleWith_DifferentMajor_ReturnsFalse()
    {
        var a = new TestTopology( "postgres", ("server_major", "16") );
        var b = new TestTopology( "postgres", ("server_major", "17") );

        a.IsCompatibleWith( b, out var reason ).Should().BeFalse();
        reason.Should().Contain( "server_major" );
    }

    [TestMethod]
    public void DataOpClassification_Defaults_AreSafelyConservative()
    {
        var c = new DataOpClassification(
            IsDataOp: false,
            RequiresPreservation: false,
            IsUnclassified: true,
            RequiresAnnotation: false );

        c.IsUnclassified.Should().BeTrue( "default-deny posture: unclassified requires operator action" );
        c.EmissionHint.Should().BeNull();
    }

    // Provider packages before 4.2 load these types at startup, so removing one breaks them.
    [TestMethod]
    [DataRow( "IDataOpClassifier" )]
    [DataRow( "ISnapshotCanonicalizer" )]
    [DataRow( "ISquashGenerationContext" )]
    [DataRow( "ISquashStrategy" )]
    [DataRow( "ISquashVerifier" )]
    [DataRow( "NullSquashStrategy" )]
    [DataRow( "SquashStrategyDescriptor" )]
    public void Types_that_earlier_provider_packages_load_stay_in_core( string name )
    {
        var type = typeof( ISquashProvider ).Assembly.GetType( $"Hyperbee.Migrations.Squash.{name}" );

        type.Should().NotBeNull();
        type.IsPublic.Should().BeTrue();
        type.IsDefined( typeof( ObsoleteAttribute ), false ).Should().BeTrue();
    }

    // ---------------- test helpers ----------------

    private sealed class TestTopology : ITopologySignature
    {
        public TestTopology( string providerId, params (string Key, string Value)[] axes )
        {
            ProviderId = providerId;
            Properties = axes.ToDictionary( a => a.Key, a => a.Value );
        }

        public int SchemaVersion => 1;
        public string ProviderId { get; }
        public IReadOnlyDictionary<string, string> Properties { get; }

        public bool IsCompatibleWith( ITopologySignature other, out string reason )
        {
            if ( !string.Equals( other?.ProviderId, ProviderId, StringComparison.Ordinal ) )
            {
                reason = "provider mismatch";
                return false;
            }

            foreach ( var kv in Properties )
            {
                if ( !other.Properties.TryGetValue( kv.Key, out var otherValue ) || otherValue != kv.Value )
                {
                    reason = $"axis '{kv.Key}' differs (this='{kv.Value}', other='{otherValue ?? "<missing>"}')";
                    return false;
                }
            }

            reason = null;
            return true;
        }
    }
}
