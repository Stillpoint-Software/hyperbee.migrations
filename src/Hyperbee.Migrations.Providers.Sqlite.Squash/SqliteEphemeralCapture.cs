using System.Reflection;
using Hyperbee.Migrations.Squash;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// Builds a scratch database with the operator's own <see cref="IMigrationHost"/> and reads
/// the schema it ends up with.
/// </summary>
public sealed class SqliteEphemeralCapture
{
    private readonly IMigrationHost _host;
    private readonly IEphemeralProvisioner _provisioner;

    public SqliteEphemeralCapture( IMigrationHost host, IEphemeralProvisioner provisioner = null )
    {
        _host = host ?? throw new ArgumentNullException( nameof( host ) );
        _provisioner = provisioner ?? new SqliteEphemeralProvisioner();
    }

    /// <summary>Applies the migrations through a version and reads the schema.</summary>
    public Task<SqliteSchemaSnapshot> CaptureAsync( SnapshotCaptureRequest request, CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( request );
        return BuildAsync( request.UpToVersion, script: null, cancellationToken );
    }

    /// <summary>
    /// Applies the migrations before the squashed range, then the generated squash, which is
    /// what a fresh install does, and reads the schema.
    /// </summary>
    public Task<SqliteSchemaSnapshot> CaptureFromGeneratedAsync(
        SquashGenerationResult.Generated generated,
        CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( generated );
        return BuildAsync( generated.Replaces[0] - 1, generated.Content, cancellationToken );
    }

    private async Task<SqliteSchemaSnapshot> BuildAsync( long upToVersion, string script, CancellationToken cancellationToken )
    {
        await using var fixture = await _provisioner.ProvisionAsync(
            new Dictionary<string, string>(), cancellationToken ).ConfigureAwait( false );

        var services = await _host.ConfigureAsync(
            new MigrationHostContext( fixture.ConnectionString ), cancellationToken ).ConfigureAwait( false );

        try
        {
            var factory = services.GetRequiredService<SqliteConnectionFactory>();
            EnsureScratchDatabase( factory, fixture );

            var options = services.GetRequiredService<SqliteMigrationOptions>();
            SquashSnapshot.StopAt( options, upToVersion );
            await services.GetRequiredService<SqliteMigrationRunner>().RunAsync( cancellationToken ).ConfigureAwait( false );

            await using var connection = await factory.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

            if ( script != null )
            {
                await using var command = connection.CreateCommand();
                command.CommandText = script;
                await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
            }

            return await SqliteSchemaSnapshot.ReadAsync(
                connection,
                [options.TableName, options.LockName, options.ReplacesName],
                cancellationToken ).ConfigureAwait( false );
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

    // A host that ignores the connection string it is given would have this apply the
    // migrations to whatever database it names instead, possibly a real one.
    private static void EnsureScratchDatabase( SqliteConnectionFactory factory, IEphemeralFixture fixture )
    {
        var expected = new SqliteConnectionStringBuilder( fixture.ConnectionString ).DataSource;
        var actual = new SqliteConnectionStringBuilder( factory.ConnectionString ).DataSource;

        if ( !string.Equals( expected, actual, StringComparison.Ordinal ) )
            throw new InvalidOperationException(
                $"The migration host connects to `{actual}`, not to the scratch database it was given. " +
                $"Build its {nameof( SqliteConnectionFactory )} from {nameof( MigrationHostContext )}.{nameof( MigrationHostContext.ConnectionString )}." );
    }
}
