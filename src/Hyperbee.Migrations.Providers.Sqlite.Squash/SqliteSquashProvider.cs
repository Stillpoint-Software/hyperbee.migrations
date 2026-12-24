using System.Globalization;
using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.Sqlite;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// SQLite implementation of <see cref="ISquashProvider"/>. Discovered by the CLI via the
/// migration assembly's reference closure (per ADR-0024); requires only a public
/// parameterless constructor.
/// </summary>
public sealed class SqliteSquashProvider : ISquashProvider
{
    private static readonly Regex AppliedVersion = new( @"^record\.(\d+)\.", RegexOptions.Compiled );

    private readonly IEphemeralProvisioner _provisioner;

    public string ProviderId => SqliteTopologySignature.ProviderIdValue;
    public string SquashFileExtension => ".sql";

    /// <summary>Used by <see cref="SquashProviderRegistry.Discover"/>.</summary>
    public SqliteSquashProvider()
        : this( provisioner: null )
    {
    }

    /// <summary>Lets the caller supply the scratch databases.</summary>
    public SqliteSquashProvider( IEphemeralProvisioner provisioner )
    {
        _provisioner = provisioner ?? new SqliteEphemeralProvisioner();
    }

    public async Task<SquashGenerationResult> GenerateAsync( SquashRequest context, CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( context );

        var capture = new SqliteEphemeralCapture( context.MigrationHost, _provisioner );

        var generationContext = new SqliteSquashGenerationContext(
            squashName: context.SquashName,
            squashVersion: context.ToVersion,
            connectionFactory: new SqliteConnectionFactory( ExistingDatabase( context.ConnectionString ) ),
            captureSnapshotAsync: capture.CaptureAsync );

        var canonicalizer = new SqliteSnapshotCanonicalizer();
        var strategy = new SchemaSnapshotStrategy( canonicalizer, new SqliteDataOpClassifier() );

        var result = await strategy.GenerateAsync(
            generationContext, context.Descriptors, context.Options, cancellationToken ).ConfigureAwait( false );

        if ( result is not SquashGenerationResult.Generated generated || context.Options?.SkipVerifyForTestingOnly == true )
            return result;

        // Applying the squash to a second temp file takes milliseconds, so every squash is
        // proven before it is written, not only the ones someone remembers to check.
        var verifier = new SqliteSquashVerifier( canonicalizer ) { CaptureFromGeneratedAsync = capture.CaptureFromGeneratedAsync };
        var verification = await verifier.VerifyAsync( generationContext, generated, cancellationToken ).ConfigureAwait( false );

        return verification is VerificationResult.Failed failed
            ? new SquashGenerationResult.Failed( $"{failed.Detail}\n{failed.DiffSummary}".TrimEnd(), failed.Cause )
            : generated;
    }

    public IReadOnlyList<MigrationSourceVerdict> ScanSource( string sourceDirectory )
    {
        if ( string.IsNullOrWhiteSpace( sourceDirectory ) )
            return [];

        return SqliteMigrationSourceScanner.Scan( sourceDirectory )
            .Select( v => new MigrationSourceVerdict
            {
                FilePath = v.FilePath,
                ClassName = v.ClassName,
                RequiresAnnotation = v.RequiresAnnotation,
                DataOpHits = v.DataOpHits,
                NonDeterminismHits = v.NonDeterminismHits
            } )
            .ToArray();
    }

    /// <summary>
    /// Reads the highest applied version. The ledger table comes from <c>table-name</c> in
    /// the environment's <c>topology:</c>, and defaults to the name
    /// <see cref="SqliteMigrationOptions"/> ships with.
    /// </summary>
    public async Task<long> ProbeLastAppliedVersionAsync(
        string liveConnectionString,
        IReadOnlyDictionary<string, string> providerOptions,
        CancellationToken cancellationToken )
    {
        var tableName = providerOptions != null
            && providerOptions.TryGetValue( "table-name", out var table )
            && !string.IsNullOrWhiteSpace( table )
            ? table
            : SqliteMigrationOptions.DefaultMigrationTable;

        await using var connection = new SqliteConnection( ExistingDatabase( liveConnectionString ) );
        await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );

        await using ( var exists = connection.CreateCommand() )
        {
            exists.CommandText = "SELECT count(*) FROM main.sqlite_schema WHERE type = 'table' AND name = @table COLLATE NOCASE";
            exists.Parameters.AddWithValue( "@table", tableName );

            // no ledger yet: nothing has been applied
            if ( (long) await exists.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false ) == 0 )
                return 0;
        }

        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT record_id FROM main.\"{tableName.Replace( "\"", "\"\"" )}\"";

        var highest = 0L;
        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
        {
            var match = AppliedVersion.Match( reader.GetString( 0 ) );
            if ( match.Success )
                highest = Math.Max( highest, long.Parse( match.Groups[1].Value, CultureInfo.InvariantCulture ) );
        }

        return highest;
    }

    // Left alone, SQLite answers a mistyped path by creating an empty database there, which
    // the fleet check would then report as an environment with nothing applied.
    private static string ExistingDatabase( string connectionString )
    {
        var builder = new SqliteConnectionStringBuilder( connectionString );

        if ( builder.Mode == SqliteOpenMode.ReadWriteCreate )
            builder.Mode = SqliteOpenMode.ReadWrite;

        return builder.ToString();
    }
}
