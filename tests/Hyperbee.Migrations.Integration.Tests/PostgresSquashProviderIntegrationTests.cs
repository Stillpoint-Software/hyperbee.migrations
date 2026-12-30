//#define INTEGRATIONS
using System.Reflection;
using Hyperbee.Migrations;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Providers.Postgres.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// End-to-end coverage for PostgresSquashProvider per ADR-0024 Week 2.
//
// Exercises the FULL CLI provider path:
//   1. Load the sample migration assembly by DLL path (avoids namespace
//      shadowing -- the sample's `Hyperbee.Migrations.Postgres.Samples`
//      tree would shadow the SDK's `Npgsql`/etc. if imported as a project
//      reference).
//   2. Discover IMigrationHost from the loaded assembly.
//   3. Build SquashRequest with the discovered host + the sample's
//      migration descriptors + a separate live-probe container connection
//      string (the strategy opens a live NpgsqlDataSource for topology
//      capture).
//   4. Invoke PostgresSquashProvider.GenerateAsync.
//   5. Provider:
//      - Asks PostgresEphemeralProvisioner for a fresh container
//      - Activates the discovered host's IMigrationHost
//      - Calls host.ConfigureAsync(ephemeral connection string)
//      - Resolves PostgresMigrationRunner + runs migrations through the
//        upper bound against the ephemeral container
//      - Runs pg_dump --schema-only via docker exec
//      - Canonicalizes and emits the squash content
//   6. Assert: SquashGenerationResult.Generated; non-empty content; file
//      extension; topology fields populated; second run produces byte-equal
//      output (determinism gate C12).

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): shared assembly-fixture container, no Docker image build,
// not multi-node. Runs on every PR.
[TestCategory( "Gating" )]
public class PostgresSquashProviderIntegrationTests
{
    // Other tests discover every migration in this assembly that has no profile.
    private const string Profile = "postgres-squash";

    private static Assembly _sampleAssembly;
    private static Testcontainers.PostgreSql.PostgreSqlContainer _liveProbeContainer;
    private static string _liveProbeConnectionString;

    [ClassInitialize( InheritanceBehavior.None )]
    public static async Task ClassSetup( TestContext context )
    {
        _sampleAssembly = LoadSampleAssembly();

        // Strategy opens an NpgsqlDataSource against ConnectionString for
        // live topology probing. Use a throwaway container so the test
        // doesn't depend on an external DB.
        _liveProbeContainer = new Testcontainers.PostgreSql.PostgreSqlBuilder( "postgres:16-alpine" )
            .WithDatabase( "probe" )
            .WithUsername( "probe" )
            .WithPassword( "probe" )
            .WithCleanUp( true )
            .Build();
        await _liveProbeContainer.StartAsync();
        // Build the connection string explicitly: Testcontainers v4.10's
        // GetConnectionString returns a URI form (postgres://...) that the
        // PgDumpSnapshotStrategy's Npgsql DataSource interprets without
        // credentials under SCRAM-SHA-256. Explicit key=value form fixes
        // the auth handshake.
        _liveProbeConnectionString = _liveProbeContainer.GetConnectionString();
        context.WriteLine( $"[setup] live probe connection: {_liveProbeConnectionString}" );
    }

    [ClassCleanup( InheritanceBehavior.None )]
    public static async Task ClassCleanup()
    {
        if ( _liveProbeContainer != null )
            await _liveProbeContainer.DisposeAsync();
    }

    [TestMethod]
    public async Task GenerateAsync_AgainstSampleAssembly_ProducesGeneratedResult()
    {
        var provider = new PostgresSquashProvider();
        var host = MigrationHostDiscovery.Discover( _sampleAssembly );

        var descriptors = DescribeSampleMigrations( _sampleAssembly, fromVersion: 1, toVersion: 9999 );
        Assert.IsTrue( descriptors.Count > 0, "Sample assembly must expose at least one [Migration]." );

        var ctx = new SquashRequest
        {
            SquashName = "Squash_CLI_IT",
            FromVersion = 1,
            ToVersion = descriptors[^1].Attribute.Version,
            ConnectionString = _liveProbeConnectionString,
            Descriptors = descriptors,
            MigrationHost = host,
            Options = new SquashGenerationOptions
            {
                LowerBound = 1,
                UpperBound = descriptors[^1].Attribute.Version
            }
        };

        var result = await provider.GenerateAsync( ctx, CancellationToken.None );

        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"GenerateAsync returned Failed: {failed.Detail}\n{failed.Cause}" );

        var gen = (SquashGenerationResult.Generated) result;
        Assert.IsFalse( string.IsNullOrWhiteSpace( gen.Content ), "Generated squash content must be non-empty." );
        Assert.IsTrue( gen.Replaces.Count >= 1, "At least one version must be replaced." );
        Assert.AreEqual( ".sql", provider.SquashFileExtension );
        Assert.IsTrue( gen.Topology.Properties.Count > 0, "Generated topology must carry at least one property." );
    }

    [TestMethod]
    public async Task GenerateAsync_RunTwice_ProducesIdenticalContent()
    {
        var provider = new PostgresSquashProvider();
        var host = MigrationHostDiscovery.Discover( _sampleAssembly );

        var descriptors = DescribeSampleMigrations( _sampleAssembly, fromVersion: 1, toVersion: 9999 );

        async Task<string> RunAsync()
        {
            var ctx = new SquashRequest
            {
                SquashName = "Squash_Det_IT",
                FromVersion = 1,
                ToVersion = descriptors[^1].Attribute.Version,
                ConnectionString = _liveProbeConnectionString,
                Descriptors = descriptors,
                MigrationHost = host,
                Options = new SquashGenerationOptions
                {
                    LowerBound = 1,
                    UpperBound = descriptors[^1].Attribute.Version
                }
            };
            var r = await provider.GenerateAsync( ctx, CancellationToken.None );
            if ( r is SquashGenerationResult.Failed f )
                Assert.Fail( $"GenerateAsync failed: {f.Detail}" );
            return ((SquashGenerationResult.Generated) r).Content;
        }

        var content1 = await RunAsync();
        var content2 = await RunAsync();

        Assert.AreEqual( content1, content2,
            "C12 determinism gate: two GenerateAsync invocations against the same migration assembly must produce byte-equal output." );
    }

    // ---- the squash on a new database, with the real runner --------------------

    // Generates a squash, deletes the originals, and runs what is left on an empty database.
    // The result has to match a database that ran the originals.
    [TestMethod]
    [DataRow( 1000L, 2000L )]
    [DataRow( 2000L, 2000L )]
    public async Task Squash_OfTheSample_BuildsTheSameDatabase( long from, long to )
    {
        var types = DescribeSampleMigrations( _sampleAssembly, 1, to ).Select( d => d.Type ).ToArray();

        await AssertBuildsTheSameDatabaseAsync( types, from, to );
    }

    [TestMethod]
    [DataRow( 10L, 20L )]
    [DataRow( 20L, 20L )]
    public async Task Squash_OfFunctionsSequencesAndTypes_BuildsTheSameDatabase( long from, long to ) =>
        await AssertBuildsTheSameDatabaseAsync( [typeof( PgBase ), typeof( PgFeatures )], from, to );

    [TestMethod]
    public async Task Squash_RangeThatAltersAnEarlierTable_IsRefused()
    {
        var result = await GenerateAsync( new Host( [typeof( PgBase ), typeof( PgAltersBase )] ), 30, 30 );

        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "Start the range" );
    }

    // A migration that builds something different each time cannot be squashed. Only running the
    // generated script can show that, so this fails if the check is ever left out.
    [TestMethod]
    public async Task Squash_ThatBuildsSomethingElse_IsRefused_UnlessTheCheckIsSkipped()
    {
        var host = new Host( [typeof( PgUnrepeatable )] );

        var result = await GenerateAsync( host, 40, 40 );
        Assert.IsInstanceOfType<SquashGenerationResult.Failed>( result );
        StringAssert.Contains( ((SquashGenerationResult.Failed) result).Detail, "byte-equal" );

        Assert.IsInstanceOfType<SquashGenerationResult.Generated>( await GenerateAsync( host, 40, 40, skipVerify: true ) );
    }

    [TestMethod]
    public async Task Probe_ReadsTheDefaultLedger()
    {
        var connectionString = await CreateDatabaseAsync();
        var provider = new PostgresSquashProvider();
        Assert.AreEqual( 0L, await provider.ProbeLastAppliedVersionAsync( connectionString, null, default ) );

        await RunAsync( new Host( [typeof( PgBase ), typeof( PgFeatures )] ), connectionString );
        Assert.AreEqual( 20L, await provider.ProbeLastAppliedVersionAsync( connectionString, null, default ) );
    }

    private static async Task AssertBuildsTheSameDatabaseAsync( Type[] originals, long from, long to )
    {
        var result = await GenerateAsync( new Host( originals ), from, to );
        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"{failed.Detail}\n{failed.Cause}" );

        var script = new SquashScript( ((SquashGenerationResult.Generated) result).Content );
        var kept = originals.Where( type => type.GetCustomAttribute<MigrationAttribute>()!.Version < from );
        var squash = (from, to) switch
        {
            (1000, 2000) => typeof( SquashOf1000And2000 ),
            (2000, 2000) => typeof( SquashOf2000 ),
            (10, 20) => typeof( SquashOf10And20 ),
            _ => typeof( SquashOf20 )
        };

        var expected = await RunAsync( new Host( originals ), await CreateDatabaseAsync() );
        var actual = await RunAsync( new Host( [.. kept, squash], script ), await CreateDatabaseAsync() );

        Assert.AreEqual( expected, actual );
    }

    private static async Task<string> CreateDatabaseAsync()
    {
        var database = "db_" + Guid.NewGuid().ToString( "n" );
        await using var admin = Npgsql.NpgsqlDataSource.Create( _liveProbeConnectionString );
        await using var create = admin.CreateCommand( $"CREATE DATABASE {database}" );
        await create.ExecuteNonQueryAsync();

        return new Npgsql.NpgsqlConnectionStringBuilder( _liveProbeConnectionString ) { Database = database }.ConnectionString;
    }

    // Runs the migrations and returns the schema and sequence positions, without the ledger.
    private static async Task<string> RunAsync( Host host, string connectionString )
    {
        await using ( var services = (ServiceProvider) await host.ConfigureAsync( new MigrationHostContext( connectionString ) ) )
            await services.GetRequiredService<PostgresMigrationRunner>().RunAsync();

        var database = new Npgsql.NpgsqlConnectionStringBuilder( connectionString ).Database;
        var schema = await ExecAsync( "pg_dump", "-U", "probe", "--schema-only", "--no-owner", "--exclude-schema=migration", database );
        var sequences = await ExecAsync( "psql", "-U", "probe", "-At", "-d", database, "-c",
            "SELECT schemaname, sequencename, last_value FROM pg_sequences ORDER BY 1, 2" );

        return string.Join( '\n', schema.Split( '\n' ).Where( line => !line.Contains( "restrict " ) ) ) + sequences;

        static async Task<string> ExecAsync( params string[] command )
        {
            var result = await _liveProbeContainer.ExecAsync( command );
            Assert.AreEqual( 0L, result.ExitCode, result.Stderr );
            return result.Stdout;
        }
    }

    private static Task<SquashGenerationResult> GenerateAsync( Host host, long from, long to, bool skipVerify = false ) =>
        new PostgresSquashProvider().GenerateAsync( new SquashRequest
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = _liveProbeConnectionString,
            Descriptors = host.Migrations
                .Select( type => new MigrationDescriptor( type, type.GetCustomAttribute<MigrationAttribute>(), [] ) )
                .Where( d => d.Attribute.Version >= from && d.Attribute.Version <= to )
                .ToArray(),
            MigrationHost = host,
            Options = new SquashGenerationOptions { LowerBound = from, UpperBound = to, SkipVerifyForTestingOnly = skipVerify }
        }, CancellationToken.None );

    private sealed class MigrationSet( Type[] types ) : Assembly
    {
        public override Type[] GetTypes() => types;
        public override AssemblyName GetName() => typeof( MigrationSet ).Assembly.GetName();
    }

    private sealed class Host( Type[] migrations, SquashScript script = null ) : IMigrationHost
    {
        public Type[] Migrations => migrations;

        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default )
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddNpgsqlDataSource( context.ConnectionString );
            services.AddSingleton( script ?? new SquashScript( null ) );
            services.AddPostgresMigrations( opts =>
            {
                opts.Assemblies = [new MigrationSet( migrations )];
                opts.Profiles.Add( Profile );
                context.OverrideOptions?.Invoke( opts );
            } );

            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }

    public sealed record SquashScript( string Sql );

    public abstract class Script( Npgsql.NpgsqlDataSource dataSource, string sql ) : Migration
    {
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            // The squash has LF line endings, and this file has CRLF in a checkout on Windows.
            await using var command = dataSource.CreateCommand( sql.ReplaceLineEndings( "\n" ) );
            await command.ExecuteNonQueryAsync( cancellationToken );
        }
    }

    [Migration( 10, null, null, true, Profile )]
    public class PgBase( Npgsql.NpgsqlDataSource d ) : Script( d, """
        CREATE SCHEMA app;
        CREATE TABLE app.users (id serial PRIMARY KEY, email text NOT NULL);
        INSERT INTO app.users (email) VALUES ('a@example.com'), ('b@example.com');
        """ );

    [Migration( 20, null, null, true, Profile )]
    public class PgFeatures( Npgsql.NpgsqlDataSource d ) : Script( d, """
        CREATE EXTENSION IF NOT EXISTS pgcrypto;
        CREATE TYPE app.status AS ENUM ('new', 'it''s; done');
        CREATE TABLE app."Order Lines" (
            id bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
            user_id int REFERENCES app.users (id),
            state app.status DEFAULT 'new');
        COMMENT ON TABLE app."Order Lines" IS 'has a ; and a '' in it';
        CREATE INDEX ix_open ON app."Order Lines" (user_id) WHERE state = 'new';
        CREATE VIEW app.open_lines AS SELECT id FROM app."Order Lines" WHERE state = 'new';
        CREATE FUNCTION app.touch() RETURNS trigger LANGUAGE plpgsql AS $body$
        BEGIN
        SET LOCAL lock_timeout = '1s';
        RESET lock_timeout;
        RAISE NOTICE '%', '
        \d stays
        ';
        RETURN NEW;
        END;
        $body$;
        CREATE FUNCTION app.count_lines() RETURNS bigint LANGUAGE sql AS 'SELECT count(*) FROM app."Order Lines"';
        CREATE TRIGGER touch BEFORE UPDATE ON app."Order Lines" FOR EACH ROW EXECUTE FUNCTION app.touch();
        CREATE SEQUENCE app."Odd Seq" START 100;
        SELECT nextval('app."Odd Seq"');
        INSERT INTO app.users (email) VALUES ('c@example.com');
        INSERT INTO app."Order Lines" (user_id) VALUES (1), (2), (3);
        """ );

    [Migration( 2001, null, null, true, Profile, Replaces = [1000, 2000] )]
    public class SquashOf1000And2000( Npgsql.NpgsqlDataSource d, SquashScript s ) : Script( d, s.Sql );

    [Migration( 2001, null, null, true, Profile, Replaces = [2000] )]
    public class SquashOf2000( Npgsql.NpgsqlDataSource d, SquashScript s ) : Script( d, s.Sql );

    [Migration( 21, null, null, true, Profile, Replaces = [10, 20] )]
    public class SquashOf10And20( Npgsql.NpgsqlDataSource d, SquashScript s ) : Script( d, s.Sql );

    [Migration( 21, null, null, true, Profile, Replaces = [20] )]
    public class SquashOf20( Npgsql.NpgsqlDataSource d, SquashScript s ) : Script( d, s.Sql );

    [Migration( 30, null, null, true, Profile )]
    public class PgAltersBase( Npgsql.NpgsqlDataSource d ) : Script( d, "ALTER TABLE app.users ADD COLUMN nickname text;" );

    [Migration( 40, null, null, true, Profile )]
    public class PgUnrepeatable( Npgsql.NpgsqlDataSource d ) : Script( d, $"CREATE TABLE t_{Guid.NewGuid():n} (id int);" );

    // ---- helpers -----------------------------------------------------------

    internal static Assembly LoadSampleAssembly()
    {
        // The Postgres sample csproj is registered as a project reference
        // with ReferenceOutputAssembly=false so MSBuild build-orders it
        // ahead of this project; the sample DLL lands next to the test
        // assembly because both targets share an output directory shape.
        // Fall back to a relative path probe if the side-by-side copy
        // didn't happen (developer environment without solution build).
        var testDir = AppContext.BaseDirectory;
        var candidate = Path.Combine( testDir, "Hyperbee.Migrations.Postgres.Samples.dll" );
        if ( File.Exists( candidate ) )
            return Assembly.LoadFrom( candidate );

        // Solution-relative fallback: the test binary sits at
        // tests/{...}/bin/{cfg}/{tfm}/. The sample binary is at
        // runners/samples/{...}/bin/{cfg}/{tfm}/.
        var tfm = Path.GetFileName( testDir.TrimEnd( Path.DirectorySeparatorChar ) );
        var cfg = Path.GetFileName( Path.GetDirectoryName( testDir.TrimEnd( Path.DirectorySeparatorChar ) ) );
        var repoRoot = Path.GetFullPath( Path.Combine( testDir, "..", "..", "..", "..", ".." ) );
        var solutionPath = Path.Combine( repoRoot,
            "runners", "samples", "Hyperbee.Migrations.Postgres.Samples", "bin", cfg!, tfm!,
            "Hyperbee.Migrations.Postgres.Samples.dll" );
        if ( File.Exists( solutionPath ) )
            return Assembly.LoadFrom( solutionPath );

        throw new FileNotFoundException(
            $"Could not locate Hyperbee.Migrations.Postgres.Samples.dll. Looked in `{candidate}` and `{solutionPath}`. " +
            "Ensure the sample project builds before this test runs (MSBuild project reference with ReferenceOutputAssembly=false should suffice)." );
    }

    internal static IReadOnlyList<MigrationDescriptor> DescribeSampleMigrations(
        Assembly assembly, long fromVersion, long toVersion )
    {
        var list = new List<MigrationDescriptor>();
        foreach ( var type in assembly.GetTypes() )
        {
            if ( !typeof( Migration ).IsAssignableFrom( type ) || type.IsAbstract )
                continue;
            var attr = type.GetCustomAttributes( typeof( MigrationAttribute ), inherit: false )
                .Cast<MigrationAttribute>()
                .FirstOrDefault();
            if ( attr == null )
                continue;
            if ( attr.Version < fromVersion || attr.Version > toVersion )
                continue;
            list.Add( new MigrationDescriptor( type, attr, Array.Empty<long>() ) );
        }
        return list.OrderBy( d => d.Attribute.Version ).ToArray();
    }
}

#endif
