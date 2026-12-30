#nullable enable
using System.Text.Json;
using System.Text.Json.Nodes;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Ast;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Dispatch;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Grammar;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Middleware;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using OpenSearch.Client;

namespace Hyperbee.Migrations.Providers.OpenSearch.Resources;

/// <summary>
/// Runs a script of statements (per ADR-0022). <see cref="OpenSearchResourceRunner{TMigration}"/> and
/// the check of a generated squash both use it, so a script that passes the check also runs as a migration.
/// </summary>
internal static class OpenSearchStatementExecutor
{
    /// <summary>Loads the body file that <c>WITH BODY @path</c> names. The second value is a label for errors.</summary>
    internal delegate JsonNode? BodyLoader( string path, string label );

    /// <summary>Runs a script that has all its bodies in it, with default options.</summary>
    public static Task RunScriptAsync( IOpenSearchClient client, string script, CancellationToken cancellationToken ) =>
        RunScriptAsync(
            new OpenSearchStatementParser(),
            new StatementDispatcher( new SafeDefaultMergeMiddleware() ),
            script,
            ( path, label ) => throw new InvalidOperationException( $"{label}: the script has no body file `{path}`." ),
            new StatementContext
            {
                Client = client,
                Options = new OpenSearchMigrationOptions(),
                TimeProvider = TimeProvider.System,
                Logger = NullLogger.Instance,
                CancellationToken = cancellationToken
            } );

    /// <param name="parser">Reads the statements.</param>
    /// <param name="dispatcher">Sends them.</param>
    /// <param name="script">The script.</param>
    /// <param name="loadBody">Loads body files.</param>
    /// <param name="template">The context that every statement gets, with its own body.</param>
    public static async Task RunScriptAsync(
        OpenSearchStatementParser parser,
        StatementDispatcher dispatcher,
        string script,
        BodyLoader loadBody,
        StatementContext template )
    {
        var i = -1;

        foreach ( var (ast, body) in ReadScript( parser, script, loadBody ) )
        {
            i++;
            template.CancellationToken.ThrowIfCancellationRequested();

            var context = new StatementContext
            {
                Client = template.Client,
                Options = template.Options,
                TimeProvider = template.TimeProvider,
                Logger = template.Logger,
                ResolvedBody = body,
                CancellationToken = template.CancellationToken
            };

            context.Logger.LogInformation( "Dispatching statement {idx}: {verb}", i, ast.Verb );

            var result = await dispatcher.DispatchAsync( ast, context ).ConfigureAwait( false );

            if ( !result.IsSuccess )
            {
                throw new MigrationException(
                    $"OpenSearch script statement {i} (`{ast.Verb}`) failed: {result.Detail ?? "unknown failure"}",
                    result.Exception ?? new InvalidOperationException( result.Detail ?? "unknown failure" ) );
            }

            context.Logger.LogInformation( "Statement {idx} {outcome}: {detail}",
                i, result.Outcome, result.Detail ?? "(no detail)" );
        }

        // R-12 PerMigration: one wait for every index that the script changed.
        await dispatcher.FlushImplicitWaitsAsync( template ).ConfigureAwait( false );
    }

    /// <summary>
    /// Reads the statements of a script. Each body is resolved when its statement is reached.
    /// </summary>
    public static IEnumerable<(StatementAst Ast, JsonNode? Body)> ReadScript(
        OpenSearchStatementParser parser, string script, BodyLoader loadBody )
    {
        // Pre-pass: extract BODIES header (named entries — paths or inline JSON).
        var headerResult = BodiesHeaderExtractor.Extract( script );

        // Second pre-pass: lift inline `WITH BODY { ... }` literals into
        // synthetic BODIES entries, replacing them with `WITH BODY $synthetic_N`
        // refs so the existing Parlot grammar parses unchanged.
        var inlineResult = InlineBodyExtractor.Extract( headerResult.RemainingScript );

        // Merge: header bodies + synthetic inline bodies. Synthetic names are
        // prefixed `synthetic_inline_` so they can't collide with author names.
        var bodies = new Dictionary<string, BodiesHeaderExtractor.BodiesEntry>(
            headerResult.Bodies, StringComparer.OrdinalIgnoreCase );
        foreach ( var (name, entry) in inlineResult.SyntheticBodies )
            bodies[name] = entry;

        var statements = parser.ParseScript( inlineResult.RewrittenScript ).ToList();

        for ( var i = 0; i < statements.Count; i++ )
            yield return (statements[i], ResolveBody( statements[i], $"statements[{i}]", bodies, loadBody ));
    }

    /// <summary>The <c>WITH BODY</c> clause of a statement, or null.</summary>
    public static BodySource? GetBodySource( StatementAst ast ) => ast switch
    {
        CreateIndexAst c => c.Body,
        ReindexAst r => r.Body,
        UpdateMappingAst um => um.Body,
        UpdateSettingsAst us => us.Body,
        CreateTemplateAst ct => ct.Body,
        CreateComponentAst cc => cc.Body,
        CreatePolicyAst cp => cp.Body,
        CreatePipelineAst cpl => cpl.Body,
        _ => null
    };

    private static JsonNode? ResolveBody(
        StatementAst ast,
        string label,
        IReadOnlyDictionary<string, BodiesHeaderExtractor.BodiesEntry> bodies,
        BodyLoader loadBody )
    {
        var source = GetBodySource( ast );
        return source switch
        {
            null => null,
            BodyFileRef fileRef => loadBody( fileRef.Path, label ),
            BodyInline inline => ParseInline( inline.Json, label ),
            BodyRef nameRef => ResolveNamed( bodies, nameRef.Name, label, loadBody ),
            _ => throw new InvalidOperationException(
                $"{label}: unsupported BodySource type `{source.GetType().Name}`." )
        };
    }

    private static JsonNode? ResolveNamed(
        IReadOnlyDictionary<string, BodiesHeaderExtractor.BodiesEntry> bodies,
        string name,
        string label,
        BodyLoader loadBody )
    {
        if ( !bodies.TryGetValue( name, out var entry ) )
        {
            throw new InvalidOperationException(
                $"{label}: `WITH BODY ${name}` not found in the script's `BODIES {{ ... }}` header. " +
                $"Either add `{name}: @path/to/file.json` (or an inline `{name}: {{ ... }}`) to the BODIES " +
                $"header, switch to `WITH BODY @path` directly, or keep this migration in `.statements.json` form." );
        }

        return entry switch
        {
            BodiesHeaderExtractor.BodiesPathEntry p => loadBody( p.Path, $"{label} bodies.{name}" ),
            BodiesHeaderExtractor.BodiesInlineEntry i => ParseInline( i.Json, $"{label} bodies.{name}" ),
            _ => throw new InvalidOperationException(
                $"{label}: unsupported BODIES entry type `{entry.GetType().Name}`." )
        };
    }

    private static JsonNode? ParseInline( string json, string label )
    {
        try
        {
            return JsonNode.Parse( json )
                ?? throw new InvalidOperationException(
                    $"{label}: inline `WITH BODY {{ ... }}` is empty JSON." );
        }
        catch ( JsonException ex )
        {
            throw new InvalidOperationException(
                $"{label}: inline `WITH BODY {{ ... }}` is not valid JSON: {ex.Message}", ex );
        }
    }
}
