using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class SqliteDataOpClassifierTests
{
    private readonly SqliteDataOpClassifier _classifier = new();

    [TestMethod]
    [DataRow( "INSERT INTO t VALUES (1)" )]
    [DataRow( "INSERT OR IGNORE INTO t VALUES (1)" )]
    [DataRow( "REPLACE INTO t VALUES (1)" )]
    [DataRow( "UPDATE t SET n = 1" )]
    [DataRow( "DELETE FROM t" )]
    [DataRow( "CREATE TABLE t AS SELECT 1" )]
    [DataRow( "WITH x AS (SELECT 1) INSERT INTO t SELECT * FROM x" )]
    [DataRow( "-- seed\nINSERT INTO t VALUES (1)" )]
    public void DataOps_ArePreserved( string statement )
    {
        var result = _classifier.Classify( statement );

        result.IsDataOp.Should().BeTrue();
        result.RequiresPreservation.Should().BeTrue();
        result.IsUnclassified.Should().BeFalse();
        result.RequiresAnnotation.Should().BeFalse();
    }

    [TestMethod]
    [DataRow( "CREATE TABLE t (id INTEGER)" )]
    [DataRow( "CREATE VIRTUAL TABLE t USING fts5(body)" )]
    [DataRow( "CREATE UNIQUE INDEX ix ON t (id)" )]
    [DataRow( "CREATE TRIGGER g AFTER INSERT ON t BEGIN DELETE FROM u; END" )]
    [DataRow( "ALTER TABLE t ADD COLUMN n" )]
    [DataRow( "DROP VIEW v" )]
    [DataRow( "PRAGMA user_version = 3" )]
    public void StructuralStatements_NeedNoAnnotation( string statement )
    {
        var result = _classifier.Classify( statement );

        result.IsDataOp.Should().BeFalse();
        result.IsUnclassified.Should().BeFalse();
        result.RequiresAnnotation.Should().BeFalse();
        result.EmissionHint.Should().BeNull();
    }

    [TestMethod]
    [DataRow( "VACUUM" )]
    [DataRow( "ATTACH 'other.db' AS other" )]
    public void UnknownStatements_AreDeniedByDefault( string statement )
    {
        var result = _classifier.Classify( statement );

        result.IsUnclassified.Should().BeTrue();
        result.RequiresAnnotation.Should().BeTrue();
    }

    [TestMethod]
    [DataRow( "created TEXT DEFAULT CURRENT_TIMESTAMP", "current_timestamp" )]
    [DataRow( "id INTEGER DEFAULT (random())", "random" )]
    [DataRow( "id BLOB DEFAULT (randomblob(16))", "randomblob" )]
    [DataRow( "created TEXT DEFAULT (datetime('now'))", "datetime" )]
    [DataRow( "created TEXT DEFAULT (strftime('%Y', 'now'))", "strftime" )]
    [DataRow( "created INTEGER DEFAULT (unixepoch())", "unixepoch" )]
    [DataRow( "created INTEGER DEFAULT (strftime('%s'))", "strftime" )]
    public void NonDeterministicDefaults_AreNamed( string column, string call )
    {
        var result = _classifier.Classify( $"CREATE TABLE t ({column})" );

        result.EmissionHint.Should().Contain( call );
        result.RequiresAnnotation.Should().BeTrue();
    }

    [TestMethod]
    [DataRow( "date(created)" )]
    [DataRow( "strftime('%Y', created)" )]
    [DataRow( "datetime('2026-01-01')" )]
    [DataRow( "random_seed" )]
    public void DeterministicExpressions_AreNotFlagged( string expression )
    {
        SqliteDataOpClassifier.ScanNonDeterminism( $"CREATE VIEW v AS SELECT {expression} FROM t" ).Should().BeEmpty();
    }
}
