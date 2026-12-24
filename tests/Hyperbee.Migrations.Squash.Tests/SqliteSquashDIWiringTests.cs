using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Providers.Sqlite.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

// Confirms AddSqliteMigrations registers all 5 squash components plus the composed
// SquashStrategyDescriptor, whose EnsureValid asserts ProviderId agreement across them.

[TestClass]
public class SqliteSquashDIWiringTests
{
    private static IServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );

        services.AddSqliteConnection( "Data Source=never-opened.db" );
        services.AddSqliteMigrations();
        return services.BuildServiceProvider();
    }

    [TestMethod]
    public void AddSqliteMigrations_RegistersSnapshotCanonicalizer()
    {
        var provider = BuildProvider();
        provider.GetRequiredService<SqliteSnapshotCanonicalizer>().Should().NotBeNull();
    }

    [TestMethod]
    public void AddSqliteMigrations_RegistersDataOpClassifier()
    {
        var provider = BuildProvider();
        provider.GetRequiredService<SqliteDataOpClassifier>().Should().NotBeNull();
    }

    [TestMethod]
    public void AddSqliteMigrations_RegistersStrategy()
    {
        var provider = BuildProvider();
        var strategy = provider.GetRequiredService<SchemaSnapshotStrategy>();
        strategy.Should().NotBeNull();
        strategy.ProviderId.Should().Be( "sqlite" );
    }

    [TestMethod]
    public void AddSqliteMigrations_RegistersVerifier()
    {
        var provider = BuildProvider();
        var verifier = provider.GetRequiredService<SqliteSquashVerifier>();
        verifier.Should().NotBeNull();
        verifier.ProviderId.Should().Be( "sqlite" );
    }

    [TestMethod]
    public void AddSqliteMigrations_RegistersDescriptor_AndItPassesEnsureValid()
    {
        var provider = BuildProvider();
        var descriptor = provider.GetRequiredService<SquashStrategyDescriptor>();

        descriptor.Should().NotBeNull();
        descriptor.TopologySignature.ProviderId.Should().Be( "sqlite" );
        descriptor.DataOpClassifier.Should().BeOfType<SqliteDataOpClassifier>();
        descriptor.Generator.Should().BeOfType<SchemaSnapshotStrategy>();
        descriptor.Verifier.Should().BeOfType<SqliteSquashVerifier>();
        descriptor.Canonicalizer.Should().BeOfType<SqliteSnapshotCanonicalizer>();
    }

    [TestMethod]
    public void AddSqliteMigrations_DescriptorResolvesAsSingleton()
    {
        var provider = BuildProvider();
        var d1 = provider.GetRequiredService<SquashStrategyDescriptor>();
        var d2 = provider.GetRequiredService<SquashStrategyDescriptor>();
        d1.Should().BeSameAs( d2 );
    }

    [TestMethod]
    public void AddSqliteMigrations_DescriptorComponentsAreSingletons()
    {
        var provider = BuildProvider();
        var d = provider.GetRequiredService<SquashStrategyDescriptor>();

        d.Canonicalizer.Should().BeSameAs( provider.GetRequiredService<SqliteSnapshotCanonicalizer>() );
        d.DataOpClassifier.Should().BeSameAs( provider.GetRequiredService<SqliteDataOpClassifier>() );
        d.Generator.Should().BeSameAs( provider.GetRequiredService<SchemaSnapshotStrategy>() );
        d.Verifier.Should().BeSameAs( provider.GetRequiredService<SqliteSquashVerifier>() );
    }
}
