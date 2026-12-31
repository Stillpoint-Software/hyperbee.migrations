using FluentAssertions;
using Hyperbee.Migrations.Providers.SqlServer.Resources;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.SqlServer;

[TestClass]
public class SqlServerBatchSplitterTests
{
    private static string[] Texts( string script ) =>
        SqlServerBatchSplitter.Split( script ).Select( batch => batch.Text.Trim() ).ToArray();

    [TestMethod]
    public void Script_without_a_separator_is_one_batch()
    {
        Texts( "SELECT 1;\nSELECT 2;" ).Should().Equal( "SELECT 1;\nSELECT 2;" );
    }

    [TestMethod]
    [DataRow( "SELECT 1\nGO\nSELECT 2" )]
    [DataRow( "SELECT 1\r\nGO\r\nSELECT 2\r\nGO\r\n" )]
    [DataRow( "SELECT 1\ngo\nSELECT 2" )]
    [DataRow( "SELECT 1\n  \tGo  \nSELECT 2" )]
    [DataRow( "SELECT 1\nGO -- next\nSELECT 2" )]
    [DataRow( "SELECT 1\nGO--next\nSELECT 2" )]
    [DataRow( "SELECT 1\nGO;\nSELECT 2" )]
    [DataRow( "SELECT 1\nGO\n\n-- nothing here but a comment is still sent\nGO\nSELECT 2", 3 )]
    [DataRow( "GO\nSELECT 1\nGO\nGO\n\nGO\nSELECT 2\nGO" )]
    public void Separator_forms_split_the_script( string script, int expected = 2 )
    {
        var texts = Texts( script );

        texts.Should().HaveCount( expected );
        texts.First().Should().Be( "SELECT 1" );
        texts.Last().Should().Be( "SELECT 2" );
    }

    [TestMethod]
    [DataRow( "PRINT 'a\nGO\nb'", DisplayName = "string" )]
    [DataRow( "PRINT 'it''s\nGO\nb'", DisplayName = "string with an escaped quote" )]
    [DataRow( "SELECT 1 AS [a]]\nGO\nb]", DisplayName = "bracketed identifier with an escaped bracket" )]
    [DataRow( "SELECT 1 AS \"a\nGO\nb\"", DisplayName = "quoted identifier" )]
    [DataRow( "/* a\nGO\nb */ SELECT 1", DisplayName = "block comment" )]
    [DataRow( "/* a /* nested */\nGO\nb */ SELECT 1", DisplayName = "nested block comment" )]
    [DataRow( "GOTO done;\ndone:", DisplayName = "GOTO" )]
    [DataRow( "SELECT 1 AS\nGone", DisplayName = "identifier that starts with GO" )]
    [DataRow( "SELECT 1 GO", DisplayName = "GO that is not alone on its line" )]
    public void Text_that_is_not_a_separator_does_not_split( string script )
    {
        Texts( script ).Should().Equal( script );
    }

    [TestMethod]
    [DataRow( "-- it's a comment\nSELECT 1\nGO\nSELECT 2" )]
    [DataRow( "SELECT '/*'\nGO\nSELECT 2" )]
    [DataRow( "SELECT '--'\nGO\nSELECT 2" )]
    [DataRow( "/* it's */ SELECT 1\nGO\nSELECT 2" )]
    public void Quotes_and_comment_markers_inside_each_other_do_not_hide_a_separator( string script )
    {
        Texts( script ).Should().HaveCount( 2 );
    }

    [TestMethod]
    public void Batches_carry_their_first_line_and_count()
    {
        var batches = SqlServerBatchSplitter.Split( "SELECT 1\nGO\nSELECT 2\nSELECT 3\nGO 5\nSELECT 4" );

        batches.Select( batch => (batch.Line, batch.Count) ).Should().Equal( (1, 1), (3, 5), (6, 1) );
    }

    [TestMethod]
    public void Count_of_zero_skips_the_batch()
    {
        Texts( "SELECT 1\nGO 0\nSELECT 2" ).Should().Equal( "SELECT 2" );
    }

    [TestMethod]
    [DataRow( "SELECT 1\nGO SELECT 2" )]
    [DataRow( "SELECT 1\nGO -1" )]
    public void Malformed_separator_is_refused( string script )
    {
        FluentActions.Invoking( () => SqlServerBatchSplitter.Split( script ) )
            .Should().Throw<MigrationException>().WithMessage( "Line 2:*" );
    }

    [TestMethod]
    [DataRow( "" )]
    [DataRow( "  \n\n" )]
    [DataRow( "GO\nGO\n" )]
    public void Script_with_nothing_to_run_has_no_batches( string script )
    {
        Texts( script ).Should().BeEmpty();
    }
}
