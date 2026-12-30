#nullable enable
namespace Hyperbee.Migrations.Providers.OpenSearch.Internal.Ast;

// CREATE PIPELINE <id> WITH BODY $body
//
// Ingest pipeline (PUT /_ingest/pipeline/<id>). PUT replaces an existing pipeline.

public sealed record CreatePipelineAst(
    string PipelineId,
    BodySource? Body
) : StatementAst
{
    public override string Verb => "CREATE PIPELINE";
}
