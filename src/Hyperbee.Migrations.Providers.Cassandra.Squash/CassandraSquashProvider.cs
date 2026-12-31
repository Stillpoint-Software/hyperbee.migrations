using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Cassandra;
using Hyperbee.Migrations.Providers.Cassandra.Parsers;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Providers.Cassandra.Squash;

/// <summary>
/// Cassandra implementation of <see cref="ISquashProvider"/>. The CLI finds it through the
/// migration assembly's references (ADR-0024).
/// </summary>
/// <remarks>
/// It builds the schema twice in a scratch container, once up to the range and once through it,
/// and writes the difference as a <c>.cql</c> script (ADR-0019). It then runs the script on a
/// third empty server and refuses the squash unless the schema comes out the same.
/// </remarks>
public sealed class CassandraSquashProvider : ISquashProvider
{
    private static readonly Regex AppliedVersion = new( @"^record\.(\d+)\.", RegexOptions.Compiled );

    private readonly IEphemeralProvisioner _provisioner;

    public string ProviderId => CassandraTopologySignature.ProviderIdValue;

    public string SquashFileExtension => ".cql";

    /// <summary>Used by <see cref="SquashProviderRegistry.Discover"/>.</summary>
    public CassandraSquashProvider()
        : this( null )
    {
    }

    /// <summary>Lets the caller supply the scratch databases.</summary>
    public CassandraSquashProvider( IEphemeralProvisioner provisioner )
    {
        _provisioner = provisioner ?? new CassandraEphemeralProvisioner();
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
            var snapshots = await Task.WhenAll(
                BuildAsync( context, replaces[0] - 1, null, cancellationToken ),
                BuildAsync( context, replaces[^1], null, cancellationToken ) ).ConfigureAwait( false );

            var (before, after) = (snapshots[0], snapshots[1]);
            var script = CassandraSquashScript.Difference( before, after );

            if ( context.Options?.SkipVerifyForTestingOnly != true )
            {
                // What a new environment does: the earlier migrations, then the squash.
                var squashed = await BuildAsync( context, replaces[0] - 1, script, cancellationToken ).ConfigureAwait( false );
                var expected = after.Render();
                var actual = squashed.Render();

                if ( expected != actual )
                    return new SquashGenerationResult.Failed(
                        "Squash verification failed: the schema built from the squash differs from the one built from the original migrations.\n" +
                        $"-- from the original migrations --\n{expected}\n-- from the squash --\n{actual}" );
            }

            return new SquashGenerationResult.Generated(
                Content: script.Length > 0 ? script.TrimEnd() + "\n" : "-- The squashed migrations made no schema changes.\n",
                Kind: ContentKind.SqlText,
                Encoding: ContentEncoding.Utf8,
                Replaces: replaces,
                Diagnostics: Diagnostics( script, before, after ).ToArray(),
                Topology: new CassandraTopologySignature( Option( context.ProviderOptions, "image", CassandraEphemeralProvisioner.DefaultImage ) ) );
        }
        catch ( MigrationException ex )
        {
            return new SquashGenerationResult.Failed( ex.Message, ex );
        }
    }

    private static IEnumerable<string> Diagnostics(
        string script,
        CassandraSnapshot before,
        CassandraSnapshot after )
    {
        if ( script.Length == 0 )
            yield return "[Empty] the range leaves the schema as it found it, so the squash has no statements.";

        foreach ( var (name, rows) in after.Rows )
        {
            var added = rows - before.Rows.GetValueOrDefault( name );

            if ( added > 0 )
                yield return
                    $"[Data] {name}: the squashed migrations added {added} row(s) that the squash does not carry. " +
                    "If a new environment needs them, write them in a [DataMigration] after the squash.";
        }
    }

    // Applies the migrations through a version, then the script if there is one, to an empty
    // server, and reads the schema.
    private async Task<CassandraSnapshot> BuildAsync(
        SquashRequest context,
        long upToVersion,
        string script,
        CancellationToken cancellationToken )
    {
        await using var fixture = await _provisioner.ProvisionAsync( context.ProviderOptions, cancellationToken ).ConfigureAwait( false );

        using var cluster = CassandraClusterFactory.Create( fixture.ConnectionString );
        using var session = await cluster.ConnectAsync().ConfigureAwait( false );

        var services = await context.MigrationHost
            .ConfigureAsync( new MigrationHostContext( fixture.ConnectionString ), cancellationToken )
            .ConfigureAwait( false );

        try
        {
            // A project that ignores the connection string would run its migrations elsewhere.
            if ( await HostIdAsync( services.GetRequiredService<ISession>() ).ConfigureAwait( false ) != await HostIdAsync( session ).ConfigureAwait( false ) )
                throw new InvalidOperationException(
                    "The session of the migration project is not connected to the scratch database. " +
                    "Create it from the connection string that the IMigrationHost receives, with CassandraClusterFactory.Create( context.ConnectionString )." );

            var options = services.GetRequiredService<CassandraMigrationOptions>();

            // The script may use the ledger's keyspace, also when no migration comes before it.
            await services.GetRequiredService<CassandraRecordStore>().InitializeAsync( cancellationToken ).ConfigureAwait( false );

            // The runner stops at ToVersion only when a migration has exactly that version, and
            // otherwise runs to the end.
            if ( HighestVersion( options, upToVersion ) is { } version )
            {
                options.ToVersion = version;
                await services.GetRequiredService<CassandraMigrationRunner>().RunAsync( cancellationToken ).ConfigureAwait( false );
                // A cancelled run returns normally.
                cancellationToken.ThrowIfCancellationRequested();
            }

            foreach ( var statement in CqlScript.Split( script ?? "" ) )
                await session.ExecuteAndAgreeAsync( new SimpleStatement( statement ), null, cancellationToken ).ConfigureAwait( false );

            return await CassandraSnapshot.ReadAsync( session, options ).ConfigureAwait( false );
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
    }

    private static async Task<Guid> HostIdAsync( ISession session ) =>
        (await session.ExecuteAsync( new SimpleStatement( "SELECT host_id FROM system.local" ) ).ConfigureAwait( false )).First().GetValue<Guid>( 0 );

    // The migrations the runner itself would pick.
    private static long? HighestVersion( CassandraMigrationOptions options, long upToVersion ) =>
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
        string.IsNullOrWhiteSpace( sourceDirectory ) ? [] : CassandraMigrationSourceScanner.Scan( sourceDirectory );

    /// <summary>
    /// Reads the highest applied version. The ledger comes from <c>keyspace</c> and
    /// <c>table-name</c> in the environment's <c>topology:</c>, or is the provider's default.
    /// </summary>
    public async Task<long> ProbeLastAppliedVersionAsync(
        string liveConnectionString,
        IReadOnlyDictionary<string, string> providerOptions,
        CancellationToken cancellationToken )
    {
        var keyspace = Option( providerOptions, "keyspace", CassandraMigrationOptions.DefaultKeyspace );
        var table = Option( providerOptions, "table-name", CassandraMigrationOptions.DefaultMigrationTable );

        using var cluster = CassandraClusterFactory.Create( liveConnectionString );
        using var session = await cluster.ConnectAsync().ConfigureAwait( false );

        var ledger = await session.ExecuteAsync( new SimpleStatement(
            "SELECT table_name FROM system_schema.tables WHERE keyspace_name = ? AND table_name = ?", keyspace, table ) ).ConfigureAwait( false );

        // No ledger yet: nothing has been applied.
        if ( !ledger.Any() )
            return 0;

        var records = await session.ExecuteAsync( new SimpleStatement( $"SELECT record_id FROM \"{keyspace}\".\"{table}\"" )
            .SetConsistencyLevel( ConsistencyLevel.Quorum ) ).ConfigureAwait( false );

        return records
            .Select( row => AppliedVersion.Match( row.GetValue<string>( 0 ) ) )
            .Where( match => match.Success )
            .Select( match => long.Parse( match.Groups[1].Value, CultureInfo.InvariantCulture ) )
            .DefaultIfEmpty( 0 )
            .Max();
    }

    private static string Option( IReadOnlyDictionary<string, string> options, string name, string defaultValue ) =>
        options != null && options.TryGetValue( name, out var value ) && !string.IsNullOrWhiteSpace( value ) ? value : defaultValue;
}
