using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Amazon.DynamoDBv2;
using Amazon.DynamoDBv2.Model;
using Hyperbee.Migrations.Providers.DynamoDB.Parsers;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Providers.DynamoDB.Squash;

/// <summary>
/// DynamoDB implementation of <see cref="ISquashProvider"/>. The CLI finds it through the
/// migration assembly's references (ADR-0024).
/// </summary>
/// <remarks>
/// It builds the tables twice in DynamoDB Local, once up to the range and once through it, and
/// writes the difference as a <c>.pql</c> script (ADR-0019). It then runs the script on a third
/// empty database and refuses the squash unless the tables come out the same.
/// </remarks>
public sealed class DynamoDBSquashProvider : ISquashProvider
{
    private static readonly Regex AppliedVersion = new( @"^record\.(\d+)\.", RegexOptions.Compiled );

    private readonly IEphemeralProvisioner _provisioner;

    public string ProviderId => DynamoDBTopologySignature.ProviderIdValue;

    public string SquashFileExtension => ".pql";

    /// <summary>Used by <see cref="SquashProviderRegistry.Discover"/>.</summary>
    public DynamoDBSquashProvider()
        : this( null )
    {
    }

    /// <summary>Lets the caller supply the scratch databases.</summary>
    public DynamoDBSquashProvider( IEphemeralProvisioner provisioner )
    {
        _provisioner = provisioner ?? new DynamoDBEphemeralProvisioner();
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
            var script = DynamoDBSquashScript.Difference( before, after );

            if ( context.Options?.SkipVerifyForTestingOnly != true )
            {
                // What a new environment does: the earlier migrations, then the squash.
                var squashed = await BuildAsync( context, replaces[0] - 1, script, cancellationToken ).ConfigureAwait( false );
                var expected = DynamoDBSquashScript.Render( after );
                var actual = DynamoDBSquashScript.Render( squashed );

                if ( expected != actual )
                    return new SquashGenerationResult.Failed(
                        "Squash verification failed: the tables built from the squash differ from the ones built from the original migrations.\n" +
                        $"-- from the original migrations --\n{expected}\n-- from the squash --\n{actual}" );
            }

            return new SquashGenerationResult.Generated(
                Content: script.Length > 0 ? script.TrimEnd() + "\n" : "-- The squashed migrations made no table changes.\n",
                Kind: ContentKind.SqlText,
                Encoding: ContentEncoding.Utf8,
                Replaces: replaces,
                Diagnostics: Diagnostics( script, before, after ).ToArray(),
                Topology: new DynamoDBTopologySignature() );
        }
        catch ( MigrationException ex )
        {
            return new SquashGenerationResult.Failed( ex.Message, ex );
        }
    }

    private static IEnumerable<string> Diagnostics(
        string script,
        IReadOnlyDictionary<string, DynamoDBTableSnapshot> before,
        IReadOnlyDictionary<string, DynamoDBTableSnapshot> after )
    {
        if ( script.Length == 0 )
            yield return "[Empty] the range leaves the tables as it found them, so the squash has no statements.";

        foreach ( var (name, table) in after )
        {
            var added = table.Items - (before.TryGetValue( name, out var old ) ? old.Items : 0);

            if ( added > 0 )
                yield return
                    $"[Data] {name}: the squashed migrations added {added} item(s) that the squash does not carry. " +
                    "If a new environment needs them, write them in a [DataMigration] after the squash.";
        }
    }

    // Applies the migrations through a version, then the script if there is one, to an empty
    // database, and reads the tables.
    private async Task<IReadOnlyDictionary<string, DynamoDBTableSnapshot>> BuildAsync(
        SquashRequest context,
        long upToVersion,
        string script,
        CancellationToken cancellationToken )
    {
        await using var fixture = await _provisioner.ProvisionAsync( context.ProviderOptions, cancellationToken ).ConfigureAwait( false );

        using var client = DynamoDBClientFactory.Create( fixture.ConnectionString );
        using var traffic = ScratchTraffic.Watch( client.Config.ServiceURL );

        var services = await context.MigrationHost
            .ConfigureAsync( new MigrationHostContext( fixture.ConnectionString ), cancellationToken )
            .ConfigureAwait( false );

        try
        {
            traffic.Check( services.GetRequiredService<IAmazonDynamoDB>() );
            var options = services.GetRequiredService<DynamoDBMigrationOptions>();

            // The runner stops at ToVersion only when a migration has exactly that version, and
            // otherwise runs to the end.
            if ( HighestVersion( options, upToVersion ) is { } version )
            {
                options.ToVersion = version;
                await services.GetRequiredService<DynamoDBMigrationRunner>().RunAsync( cancellationToken ).ConfigureAwait( false );
                // A cancelled run returns normally.
                cancellationToken.ThrowIfCancellationRequested();
            }

            // A client made here is watched as well, so the script's requests are kept.
            using var scriptClient = DynamoDBClientFactory.Create( fixture.ConnectionString );
            var executor = new DynamoDBStatementExecutor( scriptClient, null );

            foreach ( var statement in DynamoDBStatementParser.ParseScript( script ?? "" ) )
                await executor.ExecuteAsync( statement, cancellationToken ).ConfigureAwait( false );

            return await DynamoDBSnapshot.ReadAsync( client, traffic.Requests, options.TableName, cancellationToken ).ConfigureAwait( false );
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

    // The migrations the runner itself would pick.
    private static long? HighestVersion( DynamoDBMigrationOptions options, long upToVersion ) =>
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
        string.IsNullOrWhiteSpace( sourceDirectory ) ? [] : DynamoDBMigrationSourceScanner.Scan( sourceDirectory );

    /// <summary>
    /// Reads the highest applied version. The ledger table comes from <c>table-name</c> in the
    /// environment's <c>topology:</c>, or is the provider's default.
    /// </summary>
    public async Task<long> ProbeLastAppliedVersionAsync(
        string liveConnectionString,
        IReadOnlyDictionary<string, string> providerOptions,
        CancellationToken cancellationToken )
    {
        var tableName = providerOptions != null && providerOptions.TryGetValue( "table-name", out var table ) && !string.IsNullOrWhiteSpace( table )
            ? table
            : DynamoDBMigrationOptions.DefaultMigrationTable;

        using var client = DynamoDBClientFactory.Create( liveConnectionString );
        var request = new ScanRequest { TableName = tableName, ConsistentRead = true, ProjectionExpression = "record_id" };
        var highest = 0L;

        do
        {
            ScanResponse page;

            try
            {
                page = await client.ScanAsync( request, cancellationToken ).ConfigureAwait( false );
            }
            catch ( ResourceNotFoundException )
            {
                // No ledger yet: nothing has been applied.
                return 0;
            }

            foreach ( var item in page.Items ?? [] )
            {
                var match = AppliedVersion.Match( item["record_id"].S );
                if ( match.Success )
                    highest = Math.Max( highest, long.Parse( match.Groups[1].Value, CultureInfo.InvariantCulture ) );
            }

            request.ExclusiveStartKey = page.LastEvaluatedKey;
        } while ( request.ExclusiveStartKey is { Count: > 0 } );

        return highest;
    }
}
