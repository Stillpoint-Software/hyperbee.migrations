using FluentAssertions;
using Hyperbee.MigrationRunner.Couchbase;
using Hyperbee.Migrations.Providers.Couchbase;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Cli.Tests;

[TestClass]
public class CouchbaseRunnerSettingsTests
{
    [TestMethod]
    [DataRow( null )]
    [DataRow( "false" )]
    public void Locking_is_off_unless_the_settings_turn_it_on( string enabled ) =>
        Options( ("Migrations:Lock:Enabled", enabled) ).LockingEnabled.Should().BeFalse();

    [TestMethod]
    public void The_lock_settings_apply_when_locking_is_on()
    {
        var options = Options(
            ("Migrations:Lock:Enabled", "true"),
            ("Migrations:Lock:Name", "the-lock"),
            ("Migrations:Lock:ExpireInterval", "300"),
            ("Migrations:Lock:RenewInterval", "120") );

        options.LockingEnabled.Should().BeTrue();
        options.LockName.Should().Be( "the-lock" );
        options.LockExpireInterval.Should().Be( TimeSpan.FromSeconds( 300 ) );
        options.LockRenewInterval.Should().Be( TimeSpan.FromSeconds( 120 ) );
    }

    private static CouchbaseMigrationOptions Options( params (string Key, string Value)[] settings )
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection( settings.Append( ("Migrations:BucketName", "app") ).ToDictionary( x => x.Item1, x => x.Item2 ) )
            .Build();

        return new ServiceCollection()
            .AddSingleton<IConfiguration>( config )
            .AddCouchbaseMigrations( config )
            .BuildServiceProvider()
            .GetRequiredService<CouchbaseMigrationOptions>();
    }
}
