using FluentAssertions;
using Hyperbee.Migrations.Providers.Postgres.Squash;
using Hyperbee.Migrations.Providers.Sqlite.Squash;
using Microsoft.Data.Sqlite;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class SqliteTopologySignatureTests
{
    private static readonly SqliteTopologySignature Baseline = new() { LibraryMajor = 3, LibraryMinor = 50, Encoding = "UTF-8" };

    [TestMethod]
    public void IsCompatibleWith_SameOrNewerLibrary()
    {
        Baseline.IsCompatibleWith( Baseline, out var reason ).Should().BeTrue();
        reason.Should().BeNull();
        Baseline.IsCompatibleWith( Baseline with { LibraryMinor = 51 }, out _ ).Should().BeTrue();
    }

    [TestMethod]
    public void IsCompatibleWith_NamesTheDifference()
    {
        Baseline.IsCompatibleWith( Baseline with { LibraryMinor = 49 }, out var reason ).Should().BeFalse();
        reason.Should().Contain( "library_minor" );

        Baseline.IsCompatibleWith( Baseline with { LibraryMajor = 4 }, out reason ).Should().BeFalse();
        reason.Should().Contain( "library_major" );

        Baseline.IsCompatibleWith( Baseline with { Encoding = "UTF-16le" }, out reason ).Should().BeFalse();
        reason.Should().Contain( "encoding" );

        Baseline.IsCompatibleWith( new PostgresTopologySignature(), out reason ).Should().BeFalse();
        reason.Should().Contain( "postgres" );
    }

    [TestMethod]
    public async Task CaptureAsync_ReadsTheLibraryAndTheFileEncoding()
    {
        await using var connection = new SqliteConnection( "Data Source=:memory:" );
        await connection.OpenAsync();

        await using ( var command = connection.CreateCommand() )
        {
            command.CommandText = "PRAGMA encoding = 'UTF-16le'; CREATE TABLE t (id);";
            await command.ExecuteNonQueryAsync();
        }

        var signature = await SqliteTopologySignature.CaptureAsync( connection );

        signature.LibraryMajor.Should().Be( 3 );
        signature.LibraryMinor.Should().BeGreaterThan( 0 );
        signature.Encoding.Should().Be( "UTF-16le" );
        signature.Properties["encoding"].Should().Be( "UTF-16le" );
    }
}
