using System.Globalization;
using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.SqlClient;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// SQL Server implementation of <see cref="ISquashProvider"/>. The CLI finds it through the
/// migration assembly's references (ADR-0024).
/// </summary>
public sealed class SqlServerSquashProvider : ISquashProvider
{
    private static readonly Regex AppliedVersion = new( @"^record\.(\d+)\.", RegexOptions.Compiled );

    private readonly IEphemeralProvisioner _provisioner;

    public string ProviderId => SqlServerTopologySignature.ProviderIdValue;

    public string SquashFileExtension => ".sql";

    /// <summary>Used by <see cref="SquashProviderRegistry.Discover"/>.</summary>
    public SqlServerSquashProvider()
        : this( null )
    {
    }

    /// <summary>Lets the caller supply the scratch databases.</summary>
    public SqlServerSquashProvider( IEphemeralProvisioner provisioner )
    {
        _provisioner = provisioner ?? new SqlServerEphemeralProvisioner();
    }

    public async Task<SquashGenerationResult> GenerateAsync( SquashRequest context, CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( context );

        try
        {
            SqlServerTopologySignature topology;
            await using ( var connection = new SqlConnection( context.ConnectionString ) )
            {
                await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );
                topology = await SqlServerTopologySignature.CaptureAsync( connection, cancellationToken ).ConfigureAwait( false );
            }

            // The scratch server has the version of the live one, unless the user names an image.
            // The script leaves out the collation of a column that has the one of the database.
            var hints = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
            {
                ["image"] = topology.DefaultImage,
                ["collation"] = topology.Collation
            };
            foreach ( var (name, value) in context.ProviderOptions ?? new Dictionary<string, string>() )
                hints[name] = value;

            var capture = new SqlServerEphemeralCapture( context.MigrationHost, _provisioner, hints );
            var generationContext = new SqlServerSquashGenerationContext(
                context.SquashName, context.ToVersion, topology, capture.CaptureAsync, capture.CaptureFromGeneratedAsync );

            var canonicalizer = new SqlServerSnapshotCanonicalizer();

            var result = await new SqlServerSchemaStrategy( canonicalizer )
                .GenerateAsync( generationContext, context.Descriptors, context.Options, cancellationToken ).ConfigureAwait( false );

            if ( result is not SquashGenerationResult.Generated generated || context.Options?.SkipVerifyForTestingOnly == true )
                return result;

            var verification = await new SqlServerSquashVerifier( canonicalizer )
                .VerifyAsync( generationContext, generated, cancellationToken ).ConfigureAwait( false );

            return verification is VerificationResult.Failed failed
                ? new SquashGenerationResult.Failed( $"{failed.Detail}\n{failed.DiffSummary}".TrimEnd(), failed.Cause )
                : generated;
        }
        catch ( Exception ex ) when ( ex is not OperationCanceledException )
        {
            return new SquashGenerationResult.Failed( ex.Message, ex );
        }
    }

    public IReadOnlyList<MigrationSourceVerdict> ScanSource( string sourceDirectory ) =>
        string.IsNullOrWhiteSpace( sourceDirectory ) ? [] : SqlServerMigrationSourceScanner.Scan( sourceDirectory );

    /// <summary>
    /// Reads the highest applied version. The ledger comes from <c>schema-name</c> and
    /// <c>table-name</c> in the environment's <c>topology:</c>, or is the provider's default.
    /// </summary>
    public async Task<long> ProbeLastAppliedVersionAsync(
        string liveConnectionString,
        IReadOnlyDictionary<string, string> providerOptions,
        CancellationToken cancellationToken )
    {
        var schema = Option( "schema-name", SqlServerMigrationOptions.DefaultSchema );
        var table = Option( "table-name", SqlServerMigrationOptions.DefaultMigrationTable );
        var ledger = $"[{schema.Replace( "]", "]]" )}].[{table.Replace( "]", "]]" )}]";

        await using var connection = new SqlConnection( liveConnectionString );
        await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );

        await using ( var exists = new SqlCommand( "SELECT OBJECT_ID(@ledger, 'U')", connection ) )
        {
            exists.Parameters.AddWithValue( "@ledger", ledger );

            // No ledger yet: nothing has been applied.
            if ( await exists.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false ) is not int )
                return 0;
        }

        await using var command = new SqlCommand( $"SELECT record_id FROM {ledger}", connection );
        await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );

        var highest = 0L;
        while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
        {
            var match = AppliedVersion.Match( reader.GetString( 0 ) );
            if ( match.Success )
                highest = Math.Max( highest, long.Parse( match.Groups[1].Value, CultureInfo.InvariantCulture ) );
        }

        return highest;

        string Option( string name, string defaultValue ) =>
            providerOptions != null && providerOptions.TryGetValue( name, out var value ) && !string.IsNullOrWhiteSpace( value ) ? value : defaultValue;
    }
}
