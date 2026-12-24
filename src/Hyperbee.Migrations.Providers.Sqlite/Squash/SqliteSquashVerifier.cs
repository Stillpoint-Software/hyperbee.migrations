using System.Diagnostics;
using System.Text;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// SQLite squash verifier per ADR-0019. Builds one database from the original migrations
/// and one from the generated squash, and requires the two schemas to be byte-equal.
/// </summary>
/// <remarks>
/// Where the two databases come from is up to the caller, through
/// <see cref="SqliteSquashGenerationContext.CaptureSnapshotAsync"/> and
/// <see cref="CaptureFromGeneratedAsync"/>; the verifier only compares.
/// </remarks>
public sealed class SqliteSquashVerifier : ISquashVerifier
{
    public string ProviderId => SqliteTopologySignature.ProviderIdValue;

    private readonly SqliteSnapshotCanonicalizer _canonicalizer;

    /// <summary>
    /// Applies the migrations before the squashed range, then the generated squash, to an
    /// empty database, and reads the resulting schema.
    /// </summary>
    public Func<SquashGenerationResult.Generated, CancellationToken, Task<SqliteSchemaSnapshot>> CaptureFromGeneratedAsync { get; init; }

    public SqliteSquashVerifier( SqliteSnapshotCanonicalizer canonicalizer )
    {
        _canonicalizer = canonicalizer ?? throw new ArgumentNullException( nameof( canonicalizer ) );
    }

    public async Task<VerificationResult> VerifyAsync(
        ISquashGenerationContext context,
        SquashGenerationResult.Generated generated,
        CancellationToken cancellationToken = default )
    {
        if ( context is not SqliteSquashGenerationContext sqliteContext )
            return new VerificationResult.Failed(
                $"SqliteSquashVerifier requires SqliteSquashGenerationContext (received `{context?.GetType().Name ?? "<null>"}`).",
                DiffSummary: "" );

        if ( CaptureFromGeneratedAsync == null )
            return new VerificationResult.Failed(
                "SqliteSquashVerifier requires CaptureFromGeneratedAsync to be wired by the caller. " +
                "SqliteSquashProvider wires it to a temp-file database.",
                DiffSummary: "" );

        var stopwatch = Stopwatch.StartNew();

        try
        {
            var original = await sqliteContext.CaptureSnapshotAsync(
                new SnapshotCaptureRequest( "verifier-original", generated.Replaces[^1] ), cancellationToken ).ConfigureAwait( false );

            var squashed = await CaptureFromGeneratedAsync( generated, cancellationToken ).ConfigureAwait( false );

            var expected = _canonicalizer.Canonicalize( SqliteSnapshotScript.Render( original ) );
            var actual = _canonicalizer.Canonicalize( SqliteSnapshotScript.Render( squashed ) );

            if ( string.Equals( expected, actual, StringComparison.Ordinal ) )
                return new VerificationResult.Success( generated.Topology, stopwatch.Elapsed );

            return new VerificationResult.Failed(
                Detail:
                    "Squash verification failed: a database built from the generated squash does NOT byte-equal one " +
                    "built from the original migrations.",
                DiffSummary: SummarizeDiff( expected, actual ) );
        }
        catch ( OperationCanceledException )
        {
            throw;
        }
        catch ( Exception ex )
        {
            return new VerificationResult.Failed(
                Detail: $"SqliteSquashVerifier.VerifyAsync threw: {ex.Message}",
                DiffSummary: "",
                Cause: ex );
        }
    }

    private static string SummarizeDiff( string expected, string actual )
    {
        var expectedLines = expected.Split( '\n' );
        var actualLines = actual.Split( '\n' );

        var sb = new StringBuilder();
        Append( "-- only from the original migrations --", "  - ", expectedLines.Except( actualLines ) );
        Append( "-- only from the generated squash --", "  + ", actualLines.Except( expectedLines ) );
        return sb.ToString();

        void Append( string title, string prefix, IEnumerable<string> lines )
        {
            const int maxLines = 20;
            var shown = lines.Take( maxLines + 1 ).ToArray();

            sb.Append( title ).Append( '\n' );
            foreach ( var line in shown.Take( maxLines ) )
                sb.Append( prefix ).Append( line ).Append( '\n' );
            if ( shown.Length > maxLines )
                sb.Append( "  ... (truncated)\n" );
        }
    }
}
