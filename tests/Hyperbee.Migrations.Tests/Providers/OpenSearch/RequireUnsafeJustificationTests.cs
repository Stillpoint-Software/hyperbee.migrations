#nullable enable
using FluentAssertions;
using Hyperbee.Migrations.Providers.OpenSearch;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Ast;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Grammar;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.OpenSearch;

// The parser comes from the service collection, as it does for a migration, so these tests fail if
// the option no longer reaches it.
[TestClass]
public class RequireUnsafeJustificationTests
{
    [TestMethod]
    [DataRow( "REINDEX UNSAFE FROM a TO b" )]
    [DataRow( "CREATE INDEX a NO WAIT" )]
    [DataRow( "CREATE INDEX a WITH BODY $b NO WAIT" )]
    [DataRow( "REINDEX FROM a TO b NO WAIT" )]
    [DataRow( "UPDATE SETTINGS ON a WITH BODY $b NO WAIT" )]
    [DataRow( "ALIAS SWAP x FROM a TO b NO WAIT" )]
    [DataRow( "APPLY POLICY p TO a-* NO WAIT" )]
    [DataRow( "DETACH POLICY FROM INDEX a-* NO WAIT" )]
    public void A_missing_justification_is_an_error_only_when_the_option_is_on( string statement )
    {
        Parser( required: false ).Invoking( x => x.Parse( statement ) ).Should().NotThrow();

        Parser( required: true ).Invoking( x => x.Parse( statement ) )
            .Should().Throw<OpenSearchParseException>().WithMessage( "*need a justification*" );
    }

    [TestMethod]
    public void The_production_defaults_require_a_justification() =>
        Parser( required: null, production: true ).Invoking( x => x.Parse( "CREATE INDEX a NO WAIT" ) )
            .Should().Throw<OpenSearchParseException>();

    [TestMethod]
    public void A_modifier_without_a_justification_still_takes_effect()
    {
        var ast = (ReindexAst) Parser( required: false ).Parse( "REINDEX UNSAFE FROM a TO b NO WAIT" );

        ast.InjectOpTypeCreate.Should().BeFalse();
        ast.UnsafeJustification.Should().Be( OpenSearchStatementParser.NoJustification );
        ast.NoWaitJustification.Should().Be( OpenSearchStatementParser.NoJustification );
    }

    [TestMethod]
    public void A_statement_without_the_modifiers_keeps_the_safe_defaults()
    {
        var ast = (ReindexAst) Parser( required: false ).Parse( "REINDEX FROM a TO b" );

        ast.InjectOpTypeCreate.Should().BeTrue();
        ast.UnsafeJustification.Should().BeNull();
        ast.NoWaitJustification.Should().BeNull();
    }

    [TestMethod]
    [DataRow( true )]
    [DataRow( false )]
    public void A_justification_is_kept_and_an_empty_one_is_always_an_error( bool required )
    {
        var parser = Parser( required );

        ((CreateIndexAst) parser.Parse( "CREATE INDEX a NO WAIT(\"not read yet\")" )).NoWaitJustification.Should().Be( "not read yet" );

        foreach ( var statement in (string[]) ["CREATE INDEX a NO WAIT(\"\")", "CREATE INDEX a NO WAIT()", "REINDEX UNSAFE(\" \") FROM a TO b"] )
            parser.Invoking( x => x.Parse( statement ) ).Should().Throw<OpenSearchParseException>();
    }

    private static OpenSearchStatementParser Parser( bool? required, bool production = false )
    {
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
        if ( production )
            services.WithProductionDefaults();
        services.AddOpenSearchMigrations( x => x.RequireUnsafeJustification = required ?? x.RequireUnsafeJustification );

        return services.BuildServiceProvider().GetRequiredService<OpenSearchStatementParser>();
    }
}
