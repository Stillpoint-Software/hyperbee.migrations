#nullable enable
namespace Hyperbee.Migrations.Providers.OpenSearch.Internal.Ast;

// DROP PIPELINE <id> [IF EXISTS]
//
// The cluster refuses to delete a pipeline that is the default or final pipeline of an index.

public sealed record DropPipelineAst(
    string PipelineId,
    bool IfExists
) : StatementAst
{
    public override string Verb => "DROP PIPELINE";
}
