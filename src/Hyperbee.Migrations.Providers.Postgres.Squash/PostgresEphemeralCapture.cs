using Hyperbee.Migrations.Providers.Postgres.Squash;
using Hyperbee.Migrations.Squash;
using Npgsql;

namespace Hyperbee.Migrations.Providers.Postgres.Squash;

/// <summary>
/// Postgres snapshot capture orchestrator. Consumes an
/// <see cref="IEphemeralProvisioner"/> for the container lifecycle (default
/// <see cref="PostgresEphemeralProvisioner"/>); applies migrations through
/// a caller-supplied delegate; runs <c>pg_dump --schema-only</c> via
/// <c>docker exec</c>; returns a section-headered
/// <see cref="SnapshotCaptureResult"/>.
/// </summary>
public sealed class PostgresEphemeralCapture : IAsyncDisposable
{
    private readonly IEphemeralProvisioner _provisioner;
    private readonly string _image;
    private readonly Func<string, long, CancellationToken, Task> _applyMigrations;

    /// <param name="applyMigrations">
    /// Apply-through-upper-bound callback. Creates the migration ledger, also when no migration is
    /// within the bound, because a new database has one before the squash runs. Receives the ephemeral container's
    /// connection string (verbatim, with credentials) and the upper-bound
    /// version. Typically wraps the discovered <see cref="IMigrationHost"/>.
    /// IMPORTANT: the connection string must be passed through verbatim --
    /// re-deriving from <c>NpgsqlDataSource.ConnectionString</c> strips the
    /// password under Npgsql 10's secret-handling rules and breaks SCRAM
    /// auth on the ephemeral container.
    /// </param>
    /// <param name="provisioner">
    /// Optional alternate provisioner; defaults to
    /// <see cref="PostgresEphemeralProvisioner"/>.
    /// </param>
    /// <param name="image">The CockroachDB or YugabyteDB image to use, or null for the default.</param>
    public PostgresEphemeralCapture(
        Func<string, long, CancellationToken, Task> applyMigrations,
        IEphemeralProvisioner provisioner = null,
        string image = null )
    {
        _applyMigrations = applyMigrations ?? throw new ArgumentNullException( nameof( applyMigrations ) );
        _provisioner = provisioner ?? new PostgresEphemeralProvisioner();
        _image = image;
    }

    /// <summary>Applies the migrations through a version and reads the schema.</summary>
    public Task<SnapshotCaptureResult> CaptureAsync(
        SnapshotCaptureRequest request,
        CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( request );
        return BuildAsync( request.UpToVersion, request.RequiredTopology, script: null, cancellationToken );
    }

    /// <summary>
    /// Applies the migrations before the squashed range, then the generated squash, which is what
    /// a new database does, and reads the schema.
    /// </summary>
    public Task<SnapshotCaptureResult> CaptureFromGeneratedAsync(
        SquashGenerationResult.Generated generated,
        CancellationToken cancellationToken )
    {
        ArgumentNullException.ThrowIfNull( generated );
        return BuildAsync(
            generated.Replaces[0] - 1, (PostgresTopologySignature) generated.Topology, generated.Content, cancellationToken );
    }

    private async Task<SnapshotCaptureResult> BuildAsync(
        long upToVersion,
        PostgresTopologySignature topology,
        string script,
        CancellationToken cancellationToken )
    {
        var hints = new Dictionary<string, string>( StringComparer.OrdinalIgnoreCase )
        {
            ["server-major"] = topology.ServerMajor.ToString(),
            ["engine"] = topology.Engine,
            ["engine-version"] = topology.EngineVersion,
            ["image"] = _image ?? ""
        };

        await using var rawFixture = await _provisioner.ProvisionAsync( hints, cancellationToken )
            .ConfigureAwait( false );

        // The provider's pg_dump-via-exec path needs the underlying
        // PostgreSqlContainer handle. The default provisioner returns a
        // PostgresEphemeralFixture carrying it; alternate provisioners
        // (third-party, sibling-container, etc.) must do the same.
        if ( rawFixture is not PostgresEphemeralFixture pgFixture )
        {
            throw new InvalidOperationException(
                $"IEphemeralProvisioner returned `{rawFixture?.GetType().FullName}`; " +
                $"PostgresEphemeralCapture requires `{nameof( PostgresEphemeralFixture )}` " +
                "(or a derived type) so the snapshot pipeline can run pg_dump via docker exec." );
        }

        await using var dataSource = new NpgsqlDataSourceBuilder( pgFixture.ConnectionString ).Build();
        await RequireSameVersionAsync( dataSource, topology, cancellationToken ).ConfigureAwait( false );

        // Apply migrations through the connection string verbatim. See
        // the docstring on _applyMigrations for the Npgsql 10 password-
        // stripping rationale.
        await _applyMigrations( pgFixture.ConnectionString, upToVersion, cancellationToken )
            .ConfigureAwait( false );

        if ( script != null )
        {
            await using var command = dataSource.CreateCommand( script );
            await command.ExecuteNonQueryAsync( cancellationToken ).ConfigureAwait( false );
        }

        var dump = topology.Engine == PostgresEngine.CockroachDb
            ? await CockroachDbSchema.DumpAsync( dataSource, cancellationToken ).ConfigureAwait( false )
            : await DumpSchemaAsync( pgFixture, topology.Engine, cancellationToken ).ConfigureAwait( false );
        var sequenceLastValues = await CaptureSequencesAsync( dataSource, topology.Engine, cancellationToken )
            .ConfigureAwait( false );

        return new SnapshotCaptureResult( dump, sequenceLastValues );
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // Another version can print the same schema differently.
    private static async Task RequireSameVersionAsync(
        NpgsqlDataSource dataSource, PostgresTopologySignature topology, CancellationToken cancellationToken )
    {
        if ( topology.Engine == PostgresEngine.Postgres )
            return;

        await using var command = dataSource.CreateCommand( "SELECT version()" );
        var scratch = PostgresEngine.Parse( (string) await command.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false ) );

        if ( scratch.Name != topology.Engine || PostgresEngine.Series( scratch.Version ) != PostgresEngine.Series( topology.EngineVersion ) )
            throw new MigrationException(
                $"The server is {topology.Engine} {topology.EngineVersion}, but the scratch container is {scratch.Name} {scratch.Version}. " +
                "Name an image with the version of the server: `--provider-option image=<image>`." );
    }

    private static async Task<string> DumpSchemaAsync(
        PostgresEphemeralFixture fixture, string engine, CancellationToken cancellationToken )
    {
        const string options = "--schema-only --no-owner --no-privileges";

        // YugabyteDB does not listen on localhost.
        var result = await fixture.Container.ExecAsync(
            engine == PostgresEngine.YugabyteDb
                ? ["bash", "-c", $"postgres/bin/ysql_dump -h $(hostname) {options} -U yugabyte -d {fixture.Metadata["database"]}"]
                : ["pg_dump", .. options.Split( ' ' ), "-U", fixture.Metadata["username"], "-d", fixture.Metadata["database"]],
            cancellationToken ).ConfigureAwait( false );

        if ( result.ExitCode != 0 )
            throw new InvalidOperationException(
                $"pg_dump exec failed (exit={result.ExitCode}). stderr:\n{result.Stderr}" );

        return result.Stdout;
    }

    private static async Task<IReadOnlyDictionary<string, long>> CaptureSequencesAsync(
        NpgsqlDataSource dataSource, string engine, CancellationToken cancellationToken )
    {
        await using var conn = await dataSource.OpenConnectionAsync( cancellationToken ).ConfigureAwait( false );

        const string sql =
            "SELECT quote_ident(schemaname) || '.' || quote_ident(sequencename) AS qualified_name, last_value " +
            "FROM pg_sequences " +
            "WHERE schemaname NOT IN ('pg_catalog', 'information_schema') " +
            "ORDER BY qualified_name";

        var results = new SortedDictionary<string, long>( StringComparer.Ordinal );
        var unknown = new List<string>();

        await using ( var cmd = new NpgsqlCommand( sql, conn ) )
        await using ( var reader = await cmd.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false ) )
        {
            while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                var name = reader.GetString( 0 );
                if ( reader.IsDBNull( 1 ) )
                    unknown.Add( name );
                else
                    results[name] = reader.GetInt64( 1 );
            }
        }

        // In YugabyteDB, pg_sequences never has the position. The sequence itself does.
        foreach ( var name in engine == PostgresEngine.YugabyteDb ? unknown : [] )
        {
            await using var cmd = new NpgsqlCommand( $"SELECT last_value FROM {name} WHERE is_called", conn );
            if ( await cmd.ExecuteScalarAsync( cancellationToken ).ConfigureAwait( false ) is long lastValue )
                results[name] = lastValue;
        }

        return results;
    }
}
