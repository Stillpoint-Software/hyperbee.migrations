using System.Reflection;
using DotNet.Testcontainers.Containers;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Providers.Postgres.Resources;
using Hyperbee.Migrations.Providers.Postgres.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Hyperbee.Migrations.Integration.Tests.WireCompatible;

#if INTEGRATIONS

public abstract partial class WireCompatibleTests
{
    private const string SquashProfile = "wire-compatible-squash";
    private static readonly Type[] Shop = [typeof( CreatesShop ), typeof( ExtendsShop )];

    protected abstract IContainer Container { get; }
    protected abstract string ConnectionString { get; }

    // Deletes the originals and runs the generated squash on an empty database. The result has to
    // match a database that ran the originals. From 2000, the squash adds to the tables of 1000.
    [TestMethod]
    [DataRow( 1000 )]
    [DataRow( 2000 )]
    public async Task The_runner_applies_a_squash_in_place_of_the_originals( int from )
    {
        var squash = SquashProject.Compile(
            Generated( await GenerateAsync( from, 2000, Shop ) ), 2001, SquashProfile,
            "squash.sql", typeof( PostgresResourceRunner<> ), "AllSqlFromAsync( cancellationToken )" );

        var expected = await DescribeAsync( Shop );
        var actual = await DescribeAsync( [.. Shop.Take( from / 1000 - 1 ), squash] );

        Assert.AreEqual( expected, actual );

        // The dump itself can leave something out, and then both sides miss it.
        foreach ( var name in new[] { "ix_total", "ix_spent", "\"Ix Odd\"", "touch", "own_rows", "spent", "names", "note_short", "twice", "tickets", "about the shop" } )
            Assert.Contains( name, actual );
    }

    [TestMethod]
    public async Task A_squash_that_changes_an_earlier_table_is_refused()
    {
        var result = await GenerateAsync( 3000, 3000, [.. Shop, typeof( AltersShop )] );

        Assert.Contains( "Start the range", ( (SquashGenerationResult.Failed) result ).Detail );
    }

    [TestMethod]
    public async Task A_squash_needs_a_container_with_the_version_of_the_server()
    {
        var result = await GenerateAsync( 1000, 1000, Shop, new WrongServer() );

        Assert.Contains( "--provider-option image=", ( (SquashGenerationResult.Failed) result ).Detail );
    }

    [TestMethod]
    public async Task The_squash_probe_reads_the_highest_applied_version()
    {
        await using var fixture = await new SharedServer( this ).ProvisionAsync( null, default );
        var provider = new PostgresSquashProvider();

        Assert.AreEqual( 0L, await provider.ProbeLastAppliedVersionAsync( fixture.ConnectionString, null, default ) );
        await ApplyAsync( Shop, fixture.ConnectionString );
        Assert.AreEqual( 2000L, await provider.ProbeLastAppliedVersionAsync( fixture.ConnectionString, null, default ) );
    }

    // The container that the package starts by itself, as the CLI uses it. LocalOnly (ADR-0031):
    // it starts four more servers.
    [TestMethod]
    [TestCategory( "LocalOnly" )]
    public async Task A_squash_starts_its_own_server() =>
        Generated( await GenerateAsync( 2000, 2000, Shop, new PostgresEphemeralProvisioner() ) );

    private static SquashGenerationResult.Generated Generated( SquashGenerationResult result )
    {
        if ( result is SquashGenerationResult.Failed failed )
            Assert.Fail( $"{failed.Detail}\n{failed.Cause}" );

        return (SquashGenerationResult.Generated) result;
    }

    private Task<SquashGenerationResult> GenerateAsync( long from, long to, Type[] migrations, IEphemeralProvisioner provisioner = null ) =>
        new PostgresSquashProvider( provisioner ?? new SharedServer( this ) ).GenerateAsync( new SquashRequest
        {
            SquashName = "Squash",
            FromVersion = from,
            ToVersion = to,
            ConnectionString = ConnectionString,
            Descriptors = migrations
                .Select( type => new MigrationDescriptor( type, type.GetCustomAttribute<MigrationAttribute>(), [] ) )
                .Where( descriptor => descriptor.Attribute.Version >= from && descriptor.Attribute.Version <= to )
                .ToArray(),
            MigrationHost = new SquashHost( migrations ),
            Options = new SquashGenerationOptions { LowerBound = from, UpperBound = to }
        }, default );

    // The schema and the sequence positions of a new database after the runner ran the migrations.
    private async Task<string> DescribeAsync( Type[] migrations )
    {
        await using var live = await DataSource.OpenConnectionAsync();
        await using var capture = new PostgresEphemeralCapture( ( database, _, _ ) => ApplyAsync( migrations, database ), new SharedServer( this ) );

        var snapshot = await capture.CaptureAsync(
            new SnapshotCaptureRequest( "test", long.MaxValue, await PostgresTopologySignature.CaptureAsync( live, default ) ), default );

        return new PostgresSnapshotCanonicalizer().Canonicalize( snapshot.DumpText )
            + string.Join( "\n", snapshot.SequenceLastValues.Select( sequence => $"{sequence.Key} {sequence.Value}" ) );
    }

    private static async Task ApplyAsync( Type[] migrations, string connectionString )
    {
        await using var services = (ServiceProvider) await new SquashHost( migrations ).ConfigureAsync( new MigrationHostContext( connectionString ) );
        await services.GetRequiredService<PostgresMigrationRunner>().RunAsync();
    }

    // A new database on the server of this class, in place of a new server for each snapshot.
    private sealed class SharedServer( WireCompatibleTests test ) : IEphemeralProvisioner
    {
        public async Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken )
        {
            var database = $"squash_{Guid.NewGuid():N}";
            await test.ExecuteAsync( $"CREATE DATABASE {database}" );

            return new SharedFixture( test.Container, new NpgsqlConnectionStringBuilder( test.ConnectionString ) { Database = database }.ConnectionString );
        }
    }

    private sealed class SharedFixture( IContainer container, string connectionString ) : PostgresEphemeralFixture( container, connectionString )
    {
        public override ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // Ignores the engine that the squash asks for.
    private sealed class WrongServer : IEphemeralProvisioner
    {
        public Task<IEphemeralFixture> ProvisionAsync( IReadOnlyDictionary<string, string> hints, CancellationToken cancellationToken ) =>
            new PostgresEphemeralProvisioner().ProvisionAsync( new Dictionary<string, string> { ["server-major"] = "16" }, cancellationToken );
    }

    private sealed class SquashHost( Type[] migrations ) : IMigrationHost
    {
        public Task<IServiceProvider> ConfigureAsync( MigrationHostContext context, CancellationToken cancellationToken = default )
        {
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddSingleton<IConfiguration>( new ConfigurationBuilder().Build() );
            services.AddNpgsqlDataSource( context.ConnectionString );
            services.AddPostgresMigrations( options =>
            {
                options.Assemblies = [new MigrationSet( migrations )];
                options.Profiles.Add( SquashProfile );
                context.OverrideOptions?.Invoke( options );
            } );

            return Task.FromResult<IServiceProvider>( services.BuildServiceProvider() );
        }
    }

    public abstract class Script( NpgsqlDataSource dataSource, params string[] statements ) : Migration
    {
        // One at a time: these databases do not see an earlier change to a table in the same batch.
        public override async Task UpAsync( CancellationToken cancellationToken = default )
        {
            foreach ( var statement in statements )
            {
                await using var command = dataSource.CreateCommand( statement );
                await command.ExecuteNonQueryAsync( cancellationToken );
            }
        }
    }

    [Migration( 1000, null, null, true, SquashProfile )]
    public class CreatesShop( NpgsqlDataSource d ) : Script( d,
        "CREATE SCHEMA app",
        "COMMENT ON SCHEMA app IS 'about the shop'",
        "CREATE TYPE app.mood AS ENUM ('ok', 'it''s; bad')",
        "CREATE TABLE app.users (id bigint PRIMARY KEY, email text NOT NULL UNIQUE, name text DEFAULT 'a;b', mood app.mood DEFAULT 'it''s; bad', created timestamptz DEFAULT now())",
        "COMMENT ON TABLE app.users IS 'it''s; -- done'",
        "CREATE TABLE app.orders (id bigint GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY, user_id bigint REFERENCES app.users (id) ON DELETE CASCADE, total int, note text)",
        "INSERT INTO app.users (id, email) VALUES (1, 'a@example.com')",
        "INSERT INTO app.orders (user_id, total) VALUES (1, 5), (1, 6)" );

    [Migration( 2000, null, null, true, SquashProfile )]
    public class ExtendsShop( NpgsqlDataSource d ) : Script( d,
        "CREATE INDEX ix_total ON app.orders (total DESC) WHERE total > 0",
        "CREATE UNIQUE INDEX \"Ix Odd\" ON app.users (lower(email)) WHERE name <> 'x, (;'",
        "CREATE TABLE app.\"Order Lines\" (id int PRIMARY KEY, order_id bigint REFERENCES app.orders (id), note text, CONSTRAINT note_short CHECK (length(note) < 100))",
        "CREATE VIEW app.names AS SELECT id, name FROM app.users WHERE name <> 'x;y'",
        "CREATE MATERIALIZED VIEW app.spent AS SELECT user_id, sum(total) AS total FROM app.orders GROUP BY user_id",
        "CREATE INDEX ix_spent ON app.spent (total)",
        "CREATE FUNCTION app.twice(a int) RETURNS int LANGUAGE sql IMMUTABLE AS $$ SELECT a * 2; $$",
        "CREATE FUNCTION app.touch() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN NEW.name := 'x'; RETURN NEW; END; $$",
        "CREATE TRIGGER touch BEFORE UPDATE ON app.users FOR EACH ROW EXECUTE FUNCTION app.touch()",
        "ALTER TABLE app.\"Order Lines\" ENABLE ROW LEVEL SECURITY",
        "CREATE POLICY own_rows ON app.\"Order Lines\" FOR SELECT USING (order_id > 1)",
        "CREATE SEQUENCE app.tickets START 10",
        "SELECT nextval('app.tickets')" );

    [Migration( 3000, null, null, true, SquashProfile )]
    public class AltersShop( NpgsqlDataSource d ) : Script( d, "ALTER TABLE app.users ADD COLUMN nickname text" );
}

#endif
