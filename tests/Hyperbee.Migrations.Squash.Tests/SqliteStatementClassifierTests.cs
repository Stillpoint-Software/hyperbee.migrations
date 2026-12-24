using FluentAssertions;
using Hyperbee.Migrations.Providers.Sqlite.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class SqliteStatementClassifierTests
{
    // ---- splitting ---------------------------------------------------------

    [TestMethod]
    public void Split_SeparatesStatements_AndDropsCommentsBetweenThem()
    {
        SqliteStatementSplitter.Split( """
            -- first; not a statement
            CREATE TABLE a (id INTEGER);
            /* nor ; this */
            CREATE TABLE b (id INTEGER)
            """ )
            .Should().Equal( "CREATE TABLE a (id INTEGER)", "CREATE TABLE b (id INTEGER)" );
    }

    [TestMethod]
    [DataRow( "SELECT 'a;b'", DisplayName = "string" )]
    [DataRow( "SELECT 'it''s; fine'", DisplayName = "escaped quote" )]
    [DataRow( "SELECT \"a;b\"", DisplayName = "double-quoted identifier" )]
    [DataRow( "SELECT `a;b`", DisplayName = "backtick identifier" )]
    [DataRow( "SELECT [a;b]", DisplayName = "bracketed identifier" )]
    [DataRow( "SELECT 1 /* ; */ + 1", DisplayName = "block comment" )]
    [DataRow( "SELECT 1 -- ;\n + 1", DisplayName = "line comment" )]
    public void Split_IgnoresSemicolonsInsideQuotesAndComments( string statement )
    {
        SqliteStatementSplitter.Split( statement + "; SELECT 2;" ).Should().Equal( statement, "SELECT 2" );
    }

    [TestMethod]
    [DataRow( "CREATE TRIGGER t AFTER INSERT ON a BEGIN DELETE FROM b; UPDATE c SET n = 1; END", DisplayName = "two statements" )]
    [DataRow( "CREATE TEMP TRIGGER t AFTER INSERT ON a BEGIN DELETE FROM b; END", DisplayName = "temp" )]
    [DataRow( "create temporary trigger t after insert on a begin delete from b; end", DisplayName = "lower case" )]
    [DataRow( "CREATE TRIGGER t AFTER INSERT ON a BEGIN SELECT CASE WHEN 1 THEN 2 END; DELETE FROM b; END", DisplayName = "CASE ... END" )]
    [DataRow( "CREATE TRIGGER t AFTER INSERT ON a BEGIN DELETE FROM b; /* END; */ END", DisplayName = "comment before END" )]
    [DataRow( "CREATE TRIGGER t AFTER INSERT ON a BEGIN DELETE FROM b; UPDATE \"END\" SET n = 1; END", DisplayName = "quoted END" )]
    public void Split_KeepsATriggerBodyTogether( string trigger )
    {
        SqliteStatementSplitter.Split( trigger + "; SELECT 2;" ).Should().Equal( trigger, "SELECT 2" );
    }

    [TestMethod]
    public void Split_ATableNamedTrigger_IsNotATrigger()
    {
        SqliteStatementSplitter.Split( "CREATE TABLE trigger_log (id INTEGER); SELECT 1;" ).Should().HaveCount( 2 );
    }

    [TestMethod]
    [DataRow( "SELECT 'open", DisplayName = "string" )]
    [DataRow( "SELECT [open", DisplayName = "bracket" )]
    [DataRow( "SELECT 1 /* open", DisplayName = "comment" )]
    public void Split_UnterminatedText_RunsToTheEnd( string statement )
    {
        SqliteStatementSplitter.Split( statement ).Should().Equal( statement );
    }

    [TestMethod]
    public void Terminate_AfterALineComment_PutsTheSemicolonOnItsOwnLine()
    {
        SqliteStatementSplitter.Terminate( "SELECT 1" ).Should().Be( "SELECT 1;" );
        SqliteStatementSplitter.Terminate( "SELECT 1 -- one" ).Should().Be( "SELECT 1 -- one\n;" );
        SqliteStatementSplitter.Terminate( "SELECT '-- one'" ).Should().Be( "SELECT '-- one';" );
    }

    // ---- classifying -------------------------------------------------------

    [TestMethod]
    [DataRow( "CREATE TABLE users (id INTEGER)", SqliteStatementKind.CreateTable, "users" )]
    [DataRow( "CREATE TABLE IF NOT EXISTS users(id INTEGER)", SqliteStatementKind.CreateTable, "users" )]
    [DataRow( "create temp table users (id)", SqliteStatementKind.CreateTable, "users" )]
    [DataRow( "CREATE VIRTUAL TABLE notes USING fts5(body)", SqliteStatementKind.CreateVirtualTable, "notes" )]
    [DataRow( "CREATE INDEX ix ON users (id)", SqliteStatementKind.CreateIndex, "ix" )]
    [DataRow( "CREATE UNIQUE INDEX ux ON users (id)", SqliteStatementKind.CreateUniqueIndex, "ux" )]
    [DataRow( "CREATE VIEW v AS SELECT 1", SqliteStatementKind.CreateView, "v" )]
    [DataRow( "CREATE TRIGGER t AFTER INSERT ON users BEGIN SELECT 1; END", SqliteStatementKind.CreateTrigger, "t" )]
    [DataRow( "ALTER TABLE users ADD COLUMN n", SqliteStatementKind.AlterTable, "users" )]
    [DataRow( "DROP TABLE users", SqliteStatementKind.DropTable, "users" )]
    [DataRow( "DROP INDEX IF EXISTS ix", SqliteStatementKind.DropIndex, "ix" )]
    [DataRow( "DROP VIEW v", SqliteStatementKind.DropView, "v" )]
    [DataRow( "DROP TRIGGER t", SqliteStatementKind.DropTrigger, "t" )]
    [DataRow( "PRAGMA user_version = 3", SqliteStatementKind.Pragma, "user_version" )]
    [DataRow( "INSERT INTO sqlite_sequence (name, seq) VALUES ('users', 2)", SqliteStatementKind.SetSequence, "sqlite_sequence" )]
    [DataRow( "DELETE FROM sqlite_sequence WHERE name = 'users'", SqliteStatementKind.SetSequence, "sqlite_sequence" )]
    [DataRow( "INSERT INTO users VALUES (1)", SqliteStatementKind.Unknown, null )]
    [DataRow( "VACUUM", SqliteStatementKind.Unknown, null )]
    public void Classify_ReturnsKindAndName( string statement, SqliteStatementKind kind, string name )
    {
        var classified = SqliteStatementClassifier.Classify( statement );

        classified.Kind.Should().Be( kind );
        classified.ObjectName.Should().Be( name );
        classified.Body.Should().Be( statement );
    }

    [TestMethod]
    [DataRow( "CREATE TABLE \"my \"\"users\"\"\" (id)", "my \"users\"" )]
    [DataRow( "CREATE TABLE `my users` (id)", "my users" )]
    [DataRow( "CREATE TABLE [my users] (id)", "my users" )]
    [DataRow( "CREATE TABLE 'it''s' (id)", "it's" )]
    public void Classify_UnquotesTheName( string statement, string name )
    {
        SqliteStatementClassifier.Classify( statement ).ObjectName.Should().Be( name );
    }

    [TestMethod]
    public void Classify_SeparatesTheDatabaseAlias_AndSkipsALeadingComment()
    {
        var classified = SqliteStatementClassifier.Classify( "-- why\n/* and how */ CREATE TABLE main.\"users\" (id)" );

        classified.Kind.Should().Be( SqliteStatementKind.CreateTable );
        classified.SchemaName.Should().Be( "main" );
        classified.ObjectName.Should().Be( "users" );
    }
}
