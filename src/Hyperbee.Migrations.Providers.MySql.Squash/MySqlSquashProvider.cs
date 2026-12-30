using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.DependencyInjection;
using MySqlConnector;

namespace Hyperbee.Migrations.Providers.MySql.Squash;

/// <summary>
/// MySQL and MariaDB implementation of <see cref="ISquashProvider"/>. The CLI finds it through
/// the migration assembly's references (ADR-0024).
/// </summary>
/// <remarks>
/// It builds the schema twice in a scratch container, once up to the range and once through it,
/// and writes the difference as a <c>.sql</c> script (ADR-0019). It then runs the script on a
/// third empty server and refuses the squash unless the schema comes out the same.
/// </remarks>
public sealed class MySqlSquashProvider : ISquashProvider
{
    private static readonly Regex AppliedVersion = new( @"^record\.(\d+)\.", RegexOptions.Compiled );

    private readonly IEphemeralProvisioner _provisioner;

    public string ProviderId => MySqlTopologySignature.ProviderIdValue;

    public string SquashFileExtension => ".sql";

    /// <summary>Used by <see cref="SquashProviderRegistry.Discover"/>.</summary>
    public MySqlSquashProvider()
        : this( null )
    {
    }

    /// <summary>Lets the caller supply the scratch databases.</summary>
    public MySqlSquashProvider( IEphemeralProvisioner provisioner )
    {
        _provisioner = provisioner ?? new MySqlEphemeralProvisioner();
    }

    public async Task<SquashGenerationResult> GenerateAsync( SquashRequest context, CancellationToken cancellationToken )
    {
        if ( context == null )
            throw new ArgumentNullException( nameof( context ) );

        var replaces = context.Descriptors
            .Select( descriptor => descriptor.Attribute.Version )
            .Where( version => version >= context.FromVersion && version <= context.ToVersion )
            .OrderBy( version => version )
            .ToArray();

        if ( replaces.Length == 0 )
            return new SquashGenerationResult.Failed( $"No migrations in version range [{context.FromVersion}..{context.ToVersion}]." );

        try
        {
            MySqlTopologySignature topology;
            await using ( var connection = new MySqlConnection( context.ConnectionString ) )
            {
                await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );
                topology = await MySqlTopologySignature.CaptureAsync( connection, cancellationToken ).ConfigureAwait( false );
            }

            // The scratch server is of the live one's kind and version, unless the user names an image.
            var hints = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
            {
                ["image"] = topology.DefaultImage,
                ["collation"] = topology.Collation
            };
            foreach ( var (name, value) in context.ProviderOptions ?? new Dictionary<string, string>() )
                hints[name] = value;

            var snapshots = await Task.WhenAll(
                BuildAsync( context, hints, replaces[0] - 1, null, cancellationToken ),
                BuildAsync( context, hints, replaces[^1], null, cancellationToken ) ).ConfigureAwait( false );

            var (before, after) = (snapshots[0], snapshots[1]);
            var script = MySqlSquashScript.Difference( before, after );

            if ( context.Options?.SkipVerifyForTestingOnly != true )
            {
                // What a new environment does: the earlier migrations, then the squash.
                var squashed = await BuildAsync( context, hints, replaces[0] - 1, script, cancellationToken ).ConfigureAwait( false );
                var differences = MySqlSnapshot.Compare( after, squashed );

                if ( differences.Length > 0 )
                    return new SquashGenerationResult.Failed(
                        "Squash verification failed: the schema built from the squash differs from the one built from the original migrations.\n" + differences );
            }

            return new SquashGenerationResult.Generated(
                Content: script.Length > 0 ? script : "-- The squashed migrations made no schema changes.\n",
                Kind: ContentKind.SqlText,
                Encoding: ContentEncoding.Utf8,
                Replaces: replaces,
                Diagnostics: Diagnostics( script, before, after ).ToArray(),
                Topology: topology );
        }
        catch ( Exception ex ) when ( ex is MigrationException or MySqlException )
        {
            return new SquashGenerationResult.Failed( ex.Message, ex );
        }
    }

    private static IEnumerable<string> Diagnostics( string script, MySqlSnapshot before, MySqlSnapshot after )
    {
        if ( script.Length == 0 )
            yield return "[Empty] the range leaves the schema as it found it, so the squash has no statements.";

        foreach ( var (name, table) in after.Tables )
        {
            before.Tables.TryGetValue( name, out var old );

            if ( table.Rows > (old?.Rows ?? 0) )
                yield return
                    $"[Data] {name}: the squashed migrations added {table.Rows - (old?.Rows ?? 0)} row(s) that the squash does not carry. " +
                    "If a new environment needs them, write them in a [DataMigration] after the squash.";

            if ( old?.Rows > 0 && old.ColumnNames.Except( table.ColumnNames ).ToArray() is { Length: > 0 } dropped )
                yield return
                    $"[Data] {name}: rows from before the range lose {string.Join( ", ", dropped )}. " +
                    "If the range moved those values to another column first, add that step to the script.";
        }
    }

    // Applies the migrations through a version, then the script if there is one, to an empty
    // database, and reads the schema.
    private async Task<MySqlSnapshot> BuildAsync(
        SquashRequest context,
        IReadOnlyDictionary<string, string> hints,
        long upToVersion,
        string script,
        CancellationToken cancellationToken )
    {
        await using var fixture = await _provisioner.ProvisionAsync( hints, cancellationToken ).ConfigureAwait( false );

        await using var connection = new MySqlConnection( fixture.ConnectionString );
        await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );

        var services = await context.MigrationHost
            .ConfigureAsync( new MigrationHostContext( fixture.ConnectionString ), cancellationToken )
            .ConfigureAwait( false );

        try
        {
            // A project that ignores the connection string would run its migrations elsewhere.
            await using ( var other = await services.GetRequiredService<MySqlDataSource>().OpenConnectionAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                if ( other.Database != connection.Database )
                    throw new MigrationException(
                        $"The migration project connects to the database `{other.Database}`, not to the scratch database. " +
                        "Use the connection string that the IMigrationHost receives, as in new MySqlDataSource( context.ConnectionString )." );
            }

            var options = services.GetRequiredService<MySqlMigrationOptions>();

            // The runner stops at ToVersion only when a migration has exactly that version, and
            // otherwise runs to the end.
            if ( HighestVersion( options, upToVersion ) is { } version )
            {
                options.ToVersion = version;
                await services.GetRequiredService<MySqlMigrationRunner>().RunAsync( cancellationToken ).ConfigureAwait( false );

                // A canceled run returns normally.
                cancellationToken.ThrowIfCancellationRequested();
            }

            if ( !string.IsNullOrEmpty( script ) )
            {
                try
                {
                    await ExecuteAsync( script ).ConfigureAwait( false );
                }
                catch ( MySqlException ex )
                {
                    throw new MigrationException( $"The generated squash does not run: {ex.Message}\n{script}", ex );
                }
            }

            // The provider makes its own tables, in every database.
            await ExecuteAsync( $"DROP TABLE IF EXISTS `{options.ReplacesName}`, `{options.LockName}`, `{options.TableName}`" ).ConfigureAwait( false );

            return await MySqlSnapshot.ReadAsync( connection, cancellationToken ).ConfigureAwait( false );
        }
        finally
        {
            switch ( services )
            {
                case IAsyncDisposable asyncDisposable:
                    await asyncDisposable.DisposeAsync().ConfigureAwait( false );
                    break;
                case IDisposable disposable:
                    disposable.Dispose();
                    break;
            }
        }

        async Task ExecuteAsync( string sql )
        {
            await using var command = new MySqlCommand( sql, connection ) { CommandTimeout = 0 };
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }
    }

    // The migrations the runner itself would pick.
    private static long? HighestVersion( MySqlMigrationOptions options, long upToVersion ) =>
        options.Assemblies
            .SelectMany( assembly => assembly.GetTypes() )
            .Where( type => typeof( Migration ).IsAssignableFrom( type ) && !type.IsAbstract )
            .Select( type => type.GetCustomAttribute<MigrationAttribute>() )
            .Where( attribute => attribute != null && attribute.Version <= upToVersion )
            .Where( attribute => !attribute.Profiles.Any()
                || attribute.Profiles.Intersect( options.Profiles, StringComparer.OrdinalIgnoreCase ).Any() )
            .Select( attribute => (long?) attribute.Version )
            .Max();

    public IReadOnlyList<MigrationSourceVerdict> ScanSource( string sourceDirectory ) =>
        string.IsNullOrWhiteSpace( sourceDirectory ) ? [] : MySqlMigrationSourceScanner.Scan( sourceDirectory );

    /// <summary>
    /// Reads the highest applied version. The ledger comes from <c>table-name</c> in the
    /// environment's <c>topology:</c>, or is the provider's default.
    /// </summary>
    public async Task<long> ProbeLastAppliedVersionAsync(
        string liveConnectionString,
        IReadOnlyDictionary<string, string> providerOptions,
        CancellationToken cancellationToken )
    {
        var table = providerOptions != null && providerOptions.TryGetValue( "table-name", out var name ) && !string.IsNullOrWhiteSpace( name )
            ? name
            : MySqlMigrationOptions.DefaultMigrationTable;

        await using var connection = new MySqlConnection( liveConnectionString );
        await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );

        await using var command = new MySqlCommand( $"SELECT record_id FROM `{table.Replace( "`", "``" )}`", connection );
        var highest = 0L;

        try
        {
            await using var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false );

            while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                var match = AppliedVersion.Match( reader.GetString( 0 ) );
                if ( match.Success )
                    highest = Math.Max( highest, long.Parse( match.Groups[1].Value, CultureInfo.InvariantCulture ) );
            }
        }
        catch ( MySqlException ex ) when ( ex.ErrorCode == MySqlErrorCode.NoSuchTable )
        {
            // No ledger yet: nothing has been applied.
        }

        return highest;
    }
}
