using FluentAssertions;
using Hyperbee.Migrations.Providers.SqlServer.Resources;
using Hyperbee.Migrations.Providers.SqlServer.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Squash.Tests;

[TestClass]
public class SqlServerSquashTests
{
    [TestMethod]
    public void What_DacFx_writes_for_sqlcmd_goes_away()
    {
        const string script =
            """
            /*
            Deployment script for squash
            */

            GO
            SET ANSI_NULLS, ANSI_PADDING, ANSI_WARNINGS, ARITHABORT, CONCAT_NULL_YIELDS_NULL, QUOTED_IDENTIFIER ON;

            SET NUMERIC_ROUNDABORT OFF;


            GO
            :setvar DatabaseName "squash"
            :setvar DefaultDataPath ""

            GO
            :on error exit
            GO
            /*
            Detect SQLCMD mode.
            */
            :setvar __IsSqlCmdEnabled "True"
            GO
            IF N'$(__IsSqlCmdEnabled)' NOT LIKE N'True'
                BEGIN
                    SET NOEXEC ON;
                END

            GO
            USE [$(DatabaseName)];

            GO
            PRINT N'Creating Table [dbo].[it''s]...';

            GO
            CREATE TABLE [dbo].[it's] (
                [id] INT NOT NULL
            );

            GO
            SET QUOTED_IDENTIFIER OFF;

            GO
            /* mine */ CREATE PROCEDURE dbo.p AS PRINT N'x';
            GO
            PRINT N'Update complete.';

            GO
            """;

        var squash = new SqlServerSnapshotCanonicalizer().Canonicalize( script );

        SqlServerBatchSplitter.Split( squash ).Should().HaveCount( 3, "the resource runner must find each batch" );
        squash.ReplaceLineEndings( "\n" ).Should().Be(
            "CREATE TABLE [dbo].[it's] (\n    [id] INT NOT NULL\n);\nGO\n\nSET QUOTED_IDENTIFIER OFF;\nGO\n\n/* mine */ CREATE PROCEDURE dbo.p AS PRINT N'x';\n" );
    }

    [TestMethod]
    public void Line_endings_change_outside_quotes_only() =>
        new SqlServerSnapshotCanonicalizer()
            .Canonicalize( "SELECT 1, -- it's\r\n'a\r\nb', /* ' */\r\n[c\r\nd]\r\nGO\r\nSELECT 2\r\n" )
            .Should().Be( "SELECT 1, -- it's\n'a\r\nb', /* ' */\n[c\r\nd]\nGO\n\nSELECT 2\n" );

    [TestMethod]
    [DataRow( "INSERT INTO dbo.t (id) VALUES (1)", "INSERT" )]
    [DataRow( "insert dbo.t values (1)", "INSERT" )]
    [DataRow( "IF 1 = 1 UPDATE TOP (10) dbo.t WITH (ROWLOCK) SET a = 1", "UPDATE" )]
    [DataRow( "DELETE FROM dbo.t", "DELETE" )]
    [DataRow( "DELETE TOP (100) dbo.t WHERE id = 1", "DELETE" )]
    [DataRow( "DELETE [dbo].[t];", "DELETE" )]
    [DataRow( "MERGE dbo.t AS t USING dbo.s AS s ON t.id = s.id", "MERGE" )]
    [DataRow( "TRUNCATE TABLE dbo.t", "TRUNCATE" )]
    [DataRow( "SELECT * INTO dbo.copy FROM dbo.t", "SELECT INTO" )]
    [DataRow( "ALTER TABLE t ADD CONSTRAINT f FOREIGN KEY (a) REFERENCES u (a) ON DELETE CASCADE", null )]
    [DataRow( "ALTER TABLE t ADD CONSTRAINT f FOREIGN KEY (a) REFERENCES u (a) ON UPDATE SET NULL", null )]
    [DataRow( "CREATE OR ALTER TRIGGER tr ON t AFTER INSERT AS INSERT INTO log (id) SELECT id FROM inserted", null )]
    [DataRow( "GRANT INSERT, UPDATE, DELETE ON dbo.t TO app", null )]
    [DataRow( "Update of the search index failed", null )]
    public void Statements_that_write_rows_are_recognized( string sql, string verb )
    {
        SqlServerDataOpClassifier.Verb( sql ).Should().Be( verb );
        new SqlServerDataOpClassifier().Classify( sql ).IsDataOp.Should().Be( verb != null );
    }

    [TestMethod]
    public void Calls_that_differ_on_every_run_matter_only_where_rows_are_written()
    {
        var classifier = new SqlServerDataOpClassifier();

        classifier.Classify( "INSERT INTO t (id, at) VALUES (NEWID(), CURRENT_TIMESTAMP)" ).EmissionHint
            .Should().Contain( "CURRENT_TIMESTAMP, NEWID" );
        classifier.Classify( "ALTER TABLE t ADD at datetime2 DEFAULT (GETDATE())" ).EmissionHint.Should().BeNull();
    }

    [TestMethod]
    [DataRow( "command.CommandText = $\"UPDATE {table} SET a = 1\";", "UPDATE" )]
    [DataRow( "await bulkCopy.WriteToServerAsync( reader );", "SqlBulkCopy" )]
    [DataRow( "Run( \"\"\"\n                INSERT INTO t\n                VALUES (1)\n                \"\"\" );", "INSERT" )]
    public void A_migration_that_writes_rows_needs_an_annotation( string statement, string hit )
    {
        Scan( "", statement ).Should().BeEquivalentTo( new { RequiresAnnotation = true, DataOpHits = new[] { hit } } );
        Scan( "[DataMigration]", statement ).RequiresAnnotation.Should().BeFalse();
        Scan( "[StructuralOnly]", statement ).RequiresAnnotation.Should().BeFalse();
    }

    [TestMethod]
    public void A_migration_that_differs_on_every_run_needs_an_annotation()
    {
        Scan( "", "Run( DateTime.UtcNow );" ).RequiresAnnotation.Should().BeTrue();
        Scan( "", "Run( \"CREATE TABLE t (id int)\" );" ).RequiresAnnotation.Should().BeFalse();
    }

    [TestMethod]
    public void A_squash_fits_the_same_or_a_newer_server()
    {
        var signature = new SqlServerTopologySignature { MajorVersion = 16, Collation = "Latin1_General_CI_AS" };

        signature.IsCompatibleWith( signature with { MajorVersion = 17 }, out _ ).Should().BeTrue();

        foreach ( var other in new[] { signature with { MajorVersion = 15 }, signature with { IsAzure = true }, signature with { Collation = "Latin1_General_BIN2" } } )
        {
            signature.IsCompatibleWith( other, out var reason ).Should().BeFalse();
            reason.Should().NotBeNullOrEmpty();
        }
    }

    private static MigrationSourceVerdict Scan( string attribute, string statement ) =>
        SqlServerMigrationSourceScanner.ScanSource(
            $$"""
            [Migration( 1000 )] {{attribute}}
            public class M : Migration
            {
                public override async Task UpAsync( CancellationToken cancellationToken = default )
                {
                    {{statement}}
                }
            }
            """, "M.cs" ).Single();
}
