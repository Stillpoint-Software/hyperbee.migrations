#nullable enable
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Dispatch;
using Hyperbee.Migrations.Providers.OpenSearch.Internal.Grammar;
using Microsoft.Extensions.Logging;
using OpenSearch.Client;

namespace Hyperbee.Migrations.Providers.OpenSearch.Resources;

// What the service collection creates for OpenSearchResourceRunner<T>. An application with several
// providers cannot resolve IMigrationRecordStore (ADR-0023), so this asks for the OpenSearch store by
// its own type. That type is internal, so the constructor of the public class cannot name it.
internal sealed class RegisteredOpenSearchResourceRunner<TMigration>(
    IOpenSearchClient client,
    OpenSearchMigrationOptions options,
    StatementDispatcher dispatcher,
    OpenSearchStatementParser parser,
    TimeProvider timeProvider,
    ILogger<TMigration> logger,
    OpenSearchRecordStore recordStore )
    : OpenSearchResourceRunner<TMigration>( client, options, dispatcher, parser, timeProvider, logger, recordStore )
    where TMigration : Migration;
