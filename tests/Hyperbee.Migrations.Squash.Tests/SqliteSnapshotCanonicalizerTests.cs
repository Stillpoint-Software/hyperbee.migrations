using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class SqliteSnapshotCanonicalizerTests
{
    private readonly SqliteSnapshotCanonicalizer _canonicalizer = new();

    [TestMethod]
    public void Canonicalize_RemovesEditorDifferences()
    {
        var unix = "CREATE TABLE a (\n  id INTEGER\n);\nCREATE TABLE b (id);";
        var windows = "\r\nCREATE TABLE a (   \r\n  id INTEGER\t\r\n);\r\n\r\n\r\n\r\nCREATE TABLE b (id);\r\n";

        _canonicalizer.Canonicalize( windows ).Should().Be( _canonicalizer.Canonicalize( unix ) );
        _canonicalizer.Canonicalize( unix ).Should().Be( "CREATE TABLE a (\n  id INTEGER\n);\n\nCREATE TABLE b (id);\n" );
    }

    [TestMethod]
    public void Canonicalize_LeavesQuotedTextAlone()
    {
        var literal = "'two  \r\n\r\n\r\n\r\nlines  '";

        _canonicalizer.Canonicalize( $"CREATE TABLE a (n TEXT DEFAULT {literal});" ).Should().Contain( literal );
    }

    [TestMethod]
    public void Canonicalize_KeepsAStatementThatEndsInALineComment_Runnable()
    {
        _canonicalizer.Canonicalize( "CREATE VIEW v AS SELECT 1 -- one  \n;" )
            .Should().Be( "CREATE VIEW v AS SELECT 1 -- one\n;\n" );
    }

    [TestMethod]
    public void Canonicalize_IsIdempotent()
    {
        var once = _canonicalizer.Canonicalize(
            "CREATE TRIGGER t AFTER INSERT ON a BEGIN\r\n  DELETE FROM b;  \r\nEND;\r\nCREATE VIEW v AS SELECT 1 -- x\r\n;" );

        _canonicalizer.Canonicalize( once ).Should().Be( once );
        _canonicalizer.EmitScript( once ).Should().Be( once );
    }

    [TestMethod]
    public void Canonicalize_NothingToSay_IsEmpty()
    {
        _canonicalizer.Canonicalize( "-- only a comment\n" ).Should().BeEmpty();
    }
}
