using FluentAssertions;
using Hyperbee.Migrations.Providers.Cassandra.Squash;
using Hyperbee.Migrations.Providers.MySql.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

// `with` uses the init accessors, which a net8.0 project can only do when the netstandard2.1
// build of the package defines IsExternalInit itself.
[TestClass]
public class CassandraAndMySqlTopologySignatureTests
{
    [TestMethod]
    public void Cassandra_IsCompatibleWith_TheSameImageOnly()
    {
        var baseline = new CassandraTopologySignature( "cassandra:5.0" );

        baseline.IsCompatibleWith( baseline with { }, out _ ).Should().BeTrue();
        baseline.IsCompatibleWith( baseline with { Image = "cassandra:4.1" }, out var reason ).Should().BeFalse();
        reason.Should().Contain( "cassandra:4.1" );
    }

    [TestMethod]
    public void MySql_IsCompatibleWith_NamesTheDifference()
    {
        var baseline = new MySqlTopologySignature( "mysql", new Version( 8, 4 ), "utf8mb4_0900_ai_ci" );

        baseline.IsCompatibleWith( baseline with { Version = new Version( 9, 0 ) }, out _ ).Should().BeTrue();

        baseline.IsCompatibleWith( baseline with { Version = new Version( 8, 0 ) }, out var reason ).Should().BeFalse();
        reason.Should().Contain( "version" );

        baseline.IsCompatibleWith( baseline with { Engine = "mariadb" }, out reason ).Should().BeFalse();
        reason.Should().Contain( "engine" );

        baseline.IsCompatibleWith( baseline with { Collation = "latin1_swedish_ci" }, out reason ).Should().BeFalse();
        reason.Should().Contain( "collation" );
    }
}
