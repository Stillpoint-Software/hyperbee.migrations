using System.Reflection;
using Hyperbee.Migrations.Providers.SqlServer.Resources;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// Builds a scratch database with the project's own <see cref="IMigrationHost"/> and reads the
/// schema it ends up with.
/// </summary>
public sealed class SqlServerEphemeralCapture
{
    private readonly IMigrationHost _host;
    private readonly IEphemeralProvisioner _provisioner;
    private readonly IReadOnlyDictionary<string, string> _hints;

    public SqlServerEphemeralCapture( IMigrationHost host, IEphemeralProvisioner provisioner, IReadOnlyDictionary<string, string> hints )
    {
        _host = host ?? throw new ArgumentNullException( nameof( host ) );
        _provisioner = provisioner ?? throw new ArgumentNullException( nameof( provisioner ) );
        _hints = hints;
    }

    /// <summary>Applies the migrations through a version.</summary>
    public Task<SqlServerSchemaSnapshot> CaptureAsync( long upToVersion, CancellationToken cancellationToken ) =>
        BuildAsync( upToVersion, "", cancellationToken );

    /// <summary>Applies the migrations before the range and then the squash, as a new environment does.</summary>
    public Task<SqlServerSchemaSnapshot> CaptureFromGeneratedAsync( SquashGenerationResult.Generated generated, CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( generated );
        return BuildAsync( generated.Replaces[0] - 1, generated.Content, cancellationToken );
    }

    private async Task<SqlServerSchemaSnapshot> BuildAsync( long upToVersion, string script, CancellationToken cancellationToken )
    {
        await using var fixture = await _provisioner.ProvisionAsync( _hints, cancellationToken ).ConfigureAwait( false );

        var services = await _host.ConfigureAsync( new MigrationHostContext( fixture.ConnectionString ), cancellationToken ).ConfigureAwait( false );

        try
        {
            var options = services.GetRequiredService<SqlServerMigrationOptions>();

            await using ( var connection = await services.GetRequiredService<SqlServerConnectionFactory>().OpenConnectionAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                // A project that ignores the connection string would run its migrations elsewhere.
                if ( connection.Database != new SqlConnectionStringBuilder( fixture.ConnectionString ).InitialCatalog )
                    throw new InvalidOperationException(
                        $"The migration project connects to the database `{connection.Database}`, not to the scratch database. " +
                        "Use the connection string that the IMigrationHost receives, as in AddSqlServerConnection( context.ConnectionString )." );
            }

            // The script may use the ledger's schema, also when no migration comes before it.
            await services.GetRequiredService<SqlServerRecordStore>().InitializeAsync( cancellationToken ).ConfigureAwait( false );

            // The runner stops at ToVersion only when a migration has exactly that version, and
            // otherwise runs to the end.
            if ( HighestVersion( options, upToVersion ) is { } version )
            {
                options.ToVersion = version;
                await services.GetRequiredService<SqlServerMigrationRunner>().RunAsync( cancellationToken ).ConfigureAwait( false );

                // A canceled run returns normally.
                cancellationToken.ThrowIfCancellationRequested();
            }

            await using ( var connection = await services.GetRequiredService<SqlServerConnectionFactory>().OpenConnectionAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                await ExecuteAsync( "SET XACT_ABORT ON" ).ConfigureAwait( false );

                foreach ( var batch in SqlServerBatchSplitter.Split( script ) )
                    await ExecuteAsync( batch.Text ).ConfigureAwait( false );

                // The provider makes its own tables, in every database.
                var schema = Quote( options.SchemaName );
                await ExecuteAsync(
                    $"DROP TABLE IF EXISTS {schema}.{Quote( options.ReplacesName )}, {schema}.{Quote( options.LockName )}, {schema}.{Quote( options.TableName )}" )
                    .ConfigureAwait( false );

                async Task ExecuteAsync( string sql )
                {
                    await using var command = new SqlCommand( sql, connection ) { CommandTimeout = 0 };
                    await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
                }
            }

            return await SqlServerSchemaSnapshot.ReadAsync( fixture.ConnectionString, cancellationToken ).ConfigureAwait( false );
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
    private static long? HighestVersion( SqlServerMigrationOptions options, long upToVersion ) =>
        options.Assemblies
            .SelectMany( assembly => assembly.GetTypes() )
            .Where( type => typeof( Migration ).IsAssignableFrom( type ) && !type.IsAbstract )
            .Select( type => type.GetCustomAttribute<MigrationAttribute>() )
            .Where( attribute => attribute != null && attribute.Version <= upToVersion )
            .Where( attribute => !attribute.Profiles.Any()
                || attribute.Profiles.Intersect( options.Profiles, StringComparer.OrdinalIgnoreCase ).Any() )
            .Select( attribute => (long?) attribute.Version )
            .Max();

    private static string Quote( string name ) => $"[{name.Replace( "]", "]]" )}]";
}
