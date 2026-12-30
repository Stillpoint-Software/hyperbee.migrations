using FluentAssertions;
using Hyperbee.Migrations.Providers.Postgres.Squash;
using Hyperbee.Migrations.Squash;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Npgsql;

namespace Hyperbee.Migrations.Squash.Tests;

// Phase 6 — synthetic end-to-end exercise of the Postgres squash pipeline.
//
// Real Testcontainers + pg_dump verification lives in the Phase 7 integration
// suite. These tests inject a fake snapshot capture so the strategy /
// canonicalizer / classifier wire path runs cleanly without Docker.
//
// Topology capture also requires a live Postgres connection; we exercise it
// only in the integration suite. For these unit-level tests we hand-build a
// PostgresTopologySignature.

[TestClass]
public class PostgresSquashEndToEndTests
{
    [TestMethod]
    public async Task DataOpClassifier_FlagsNonDeterminism()
    {
        var classifier = new PostgresDataOpClassifier();

        var c1 = classifier.Classify( "INSERT INTO app.audit (created_at) VALUES (now())" );
        c1.IsDataOp.Should().BeTrue();
        c1.RequiresPreservation.Should().BeTrue();
        c1.EmissionHint.Should().Contain( "now" );
        c1.RequiresAnnotation.Should().BeTrue();

        var c2 = classifier.Classify( "CREATE TABLE app.t (id uuid DEFAULT gen_random_uuid())" );
        c2.IsDataOp.Should().BeFalse();
        c2.EmissionHint.Should().Contain( "gen_random_uuid" );

        await Task.CompletedTask;
    }

    [TestMethod]
    public async Task DataOpClassifier_DoBlock_RequiresPreservation()
    {
        var c = new PostgresDataOpClassifier()
            .Classify( "DO $$ BEGIN INSERT INTO app.t VALUES (1); END $$;" );

        c.IsDataOp.Should().BeTrue();
        c.RequiresPreservation.Should().BeTrue();
        c.IsUnclassified.Should().BeFalse();
    }

    [TestMethod]
    public async Task DataOpClassifier_UnknownVerb_DefaultDeny()
    {
        var c = new PostgresDataOpClassifier().Classify( "VACUUM ANALYZE app.t" );

        c.IsUnclassified.Should().BeTrue( "VACUUM is not in the recognized verb set" );
        c.RequiresAnnotation.Should().BeTrue();
        await Task.CompletedTask;
    }

    [TestMethod]
    public void TopologySignature_IsCompatibleWith_Self_ReturnsTrue()
    {
        var sig = new PostgresTopologySignature
        {
            ServerMajor = 16,
            ServerMinor = 13,
            Extensions = new[] { "pgcrypto", "uuid-ossp" },
            CollationProvider = "C",
            LocaleProvider = "libc",
            ServerEncoding = "UTF8"
        };

        sig.IsCompatibleWith( sig, out var reason ).Should().BeTrue();
        reason.Should().BeNullOrEmpty();
    }

    [TestMethod]
    public void TopologySignature_DifferentMajor_Incompatible()
    {
        var sig16 = new PostgresTopologySignature { ServerMajor = 16, ServerMinor = 13, ServerEncoding = "UTF8", CollationProvider = "C", LocaleProvider = "libc" };
        var sig17 = sig16 with { ServerMajor = 17 };

        sig16.IsCompatibleWith( sig17, out var reason ).Should().BeFalse();
        reason.Should().Contain( "server_major" );
    }

    [TestMethod]
    public void TopologySignature_ExtensionAdded_Incompatible()
    {
        var a = new PostgresTopologySignature
        {
            ServerMajor = 16,
            Extensions = new[] { "pgcrypto" },
            CollationProvider = "C",
            LocaleProvider = "libc",
            ServerEncoding = "UTF8"
        };
        var b = a with { Extensions = new[] { "pgcrypto", "uuid-ossp" } };

        a.IsCompatibleWith( b, out var reason ).Should().BeFalse();
        reason.Should().Contain( "extension set" );
        reason.Should().Contain( "uuid-ossp" );
    }

    [TestMethod]
    public void Canonicalizer_StripsPgDumpPreambleAndDirectives()
    {
        var raw = """
            --
            -- PostgreSQL database dump
            --

            \restrict 4Pt21ZeOK

            -- Dumped from database version 16.13
            -- Dumped by pg_dump version 16.13

            SET statement_timeout = 0;
            SET lock_timeout = 0;
            SELECT pg_catalog.set_config('search_path', '', false);

            --
            -- Name: app; Type: SCHEMA; Schema: -; Owner: -
            --

            CREATE SCHEMA app;

            \unrestrict 4Pt21ZeOK
            """;

        var canon = new PostgresSnapshotCanonicalizer().Canonicalize( raw );

        canon.Should().NotContain( "PostgreSQL database dump" );
        canon.Should().NotContain( "\\restrict" );
        canon.Should().NotContain( "SET statement_timeout" );
        canon.Should().NotContain( "set_config" );
        canon.Should().Contain( "CREATE SCHEMA app" );
    }

    [TestMethod]
    public void Canonicalizer_Refuses_CreateIndexConcurrently()
    {
        var raw = "CREATE INDEX CONCURRENTLY idx_x ON app.t (col);";
        var canon = new PostgresSnapshotCanonicalizer();

        var act = () => canon.Canonicalize( raw );
        act.Should().Throw<MigrationException>().WithMessage( "*CONCURRENTLY*ADR-0019*A2*" );
    }

    // ---- the script: only what the range adds --------------------------------

    private const string Before = """
        SET statement_timeout = 0;
        CREATE SCHEMA migration;
        CREATE TABLE migration.ledger (record_id text NOT NULL);
        CREATE TABLE app.users (id int);
        ALTER TABLE ONLY app.users ADD CONSTRAINT users_pkey PRIMARY KEY (id);
        """;

    private static SnapshotCaptureResult Snapshot( string dump, params (string Name, long Value)[] sequences ) =>
        new( dump, sequences.ToDictionary( s => s.Name, s => s.Value ) );

    // The runner has already created the ledger when a new database reaches the squash.
    [TestMethod]
    public void Script_LeavesOutTheLedgerAndEarlierMigrations()
    {
        var script = PostgresSnapshotScript.Difference(
            Snapshot( Before, ("app.old_seq", 5), ("app.\"Odd'Seq\"", 1) ),
            Snapshot( Before + "\nCREATE TABLE app.orders (id int);", ("app.old_seq", 5), ("app.\"Odd'Seq\"", 9), ("app.new_seq", 3) ) );

        script.Should().Be(
            "CREATE TABLE app.orders (id int);\n\n" +
            "SELECT setval('app.\"Odd''Seq\"', 9, true);\n\n" +
            "SELECT setval('app.new_seq', 3, true);\n" );
    }

    [TestMethod]
    public void Script_RangeThatChangesAnEarlierObject_IsRefused()
    {
        var act = () => PostgresSnapshotScript.Difference(
            Snapshot( Before ), Snapshot( Before.Replace( "users (id int)", "users (id int, email text)" ) ) );

        act.Should().Throw<MigrationException>().WithMessage( "*Start the range*CREATE TABLE app.users*" );
    }

    [TestMethod]
    public void Script_RangeThatAddsNothing_IsEmpty() =>
        PostgresSnapshotScript.Difference( Snapshot( Before ), Snapshot( Before ) ).Should().BeEmpty();

    [TestMethod]
    public void Script_WithAFunction_TurnsBodyChecksOffAndBackOn()
    {
        var script = PostgresSnapshotScript.Difference(
            Snapshot( Before ), Snapshot( Before + "\nCREATE FUNCTION app.f() RETURNS int LANGUAGE sql AS $$SELECT 1$$;" ) );

        script.Should().StartWith( "SET check_function_bodies = false;" ).And.EndWith( "RESET check_function_bodies;\n" );
    }

    // Lines in a body can look like the lines that pg_dump adds around the schema.
    [TestMethod]
    public void Canonicalizer_KeepsFunctionBodiesWhole()
    {
        const string function = """
            CREATE FUNCTION app.f() RETURNS text
                LANGUAGE plpgsql
                AS $$
            BEGIN
            SET LOCAL lock_timeout = '1s';
            RESET lock_timeout;
            -- a comment; with a semicolon
            RETURN '
            \d is not a psql command here
            ';
            END;
            $$
            """;
        var expected = function.ReplaceLineEndings( "\n" ) + ";\n";

        new PostgresSnapshotCanonicalizer().Canonicalize( "SET row_security = off;\n" + function + ";\n" ).Should().Be( expected );
    }

    [TestMethod]
    public void Canonicalizer_RefusesAtomicFunctionBodies()
    {
        var act = () => new PostgresSnapshotCanonicalizer().Canonicalize(
            "CREATE FUNCTION app.one() RETURNS integer\n    LANGUAGE sql\n    BEGIN ATOMIC\n SELECT 1;\nEND;" );

        act.Should().Throw<MigrationException>().WithMessage( "*BEGIN ATOMIC*app.one*" );
    }

    [TestMethod]
    public async Task Verifier_DifferentSequencePosition_Fails()
    {
        var context = new PostgresSquashGenerationContext(
            squashName: "Squash_5000",
            squashVersion: 5000L,
            dataSource: NpgsqlDataSource.Create( "Host=localhost;Port=1;Database=none;Username=none;Password=none" ),
            captureSnapshotAsync: ( _, _ ) => Task.FromResult( Snapshot( Before, ("app.s", 7) ) ) );

        var verifier = new PostgresSquashVerifier( new PostgresSnapshotCanonicalizer() )
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( Snapshot( Before, ("app.s", 1) ) )
        };

        var result = await verifier.VerifyAsync( context, new SquashGenerationResult.Generated(
            "", ContentKind.SqlText, ContentEncoding.Utf8, [1L], [], new PostgresTopologySignature { ServerMajor = 16 } ) );

        result.Should().BeOfType<VerificationResult.Failed>().Which.DiffSummary.Should().Contain( "app.s" );
    }

    [TestMethod]
    public async Task Verifier_RoundTrip_BytePequal_Succeeds()
    {
        var topology = new PostgresTopologySignature
        {
            ServerMajor = 16,
            Extensions = new[] { "pgcrypto" },
            CollationProvider = "C",
            LocaleProvider = "libc",
            ServerEncoding = "UTF8"
        };

        var dumpText = "CREATE SCHEMA app;\nCREATE TABLE app.t (id int);\n";

        var generated = new SquashGenerationResult.Generated(
            Content: dumpText,
            Kind: ContentKind.SqlText,
            Encoding: ContentEncoding.Utf8,
            Replaces: new[] { 1L, 2L, 3L },
            Diagnostics: Array.Empty<string>(),
            Topology: topology );

        var ctx = new PostgresSquashGenerationContext(
            squashName: "Squash_5000",
            squashVersion: 5000L,
            dataSource: NpgsqlDataSource.Create( "Host=localhost;Port=1;Database=none;Username=none;Password=none" ),
            captureSnapshotAsync: ( _, _ ) => Task.FromResult( new SnapshotCaptureResult(
                DumpText: dumpText,
                SequenceLastValues: new Dictionary<string, long>() ) ) );

        var verifier = new PostgresSquashVerifier( new PostgresSnapshotCanonicalizer() )
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( new SnapshotCaptureResult(
                DumpText: dumpText,
                SequenceLastValues: new Dictionary<string, long>() ) )
        };

        var result = await verifier.VerifyAsync( ctx, generated );

        result.Should().BeOfType<VerificationResult.Success>();
    }

    [TestMethod]
    public async Task Verifier_RoundTrip_Differs_ProducesFailedWithDiff()
    {
        var topology = new PostgresTopologySignature
        {
            ServerMajor = 16,
            Extensions = new[] { "pgcrypto" },
            CollationProvider = "C",
            LocaleProvider = "libc",
            ServerEncoding = "UTF8"
        };

        var historicalDump = "CREATE SCHEMA app;\nCREATE TABLE app.t (id int);\n";
        var generatedDump = "CREATE SCHEMA app;\nCREATE TABLE app.t (id int, extra text);\n";

        var generated = new SquashGenerationResult.Generated(
            Content: generatedDump,
            Kind: ContentKind.SqlText,
            Encoding: ContentEncoding.Utf8,
            Replaces: new[] { 1L, 2L, 3L },
            Diagnostics: Array.Empty<string>(),
            Topology: topology );

        var ctx = new PostgresSquashGenerationContext(
            squashName: "Squash_5000",
            squashVersion: 5000L,
            dataSource: NpgsqlDataSource.Create( "Host=localhost;Port=1;Database=none;Username=none;Password=none" ),
            captureSnapshotAsync: ( _, _ ) => Task.FromResult( new SnapshotCaptureResult(
                DumpText: historicalDump,
                SequenceLastValues: new Dictionary<string, long>() ) ) );

        var verifier = new PostgresSquashVerifier( new PostgresSnapshotCanonicalizer() )
        {
            CaptureFromGeneratedAsync = ( _, _ ) => Task.FromResult( new SnapshotCaptureResult(
                DumpText: generatedDump,
                SequenceLastValues: new Dictionary<string, long>() ) )
        };

        var result = await verifier.VerifyAsync( ctx, generated );

        var failed = result.Should().BeOfType<VerificationResult.Failed>().Subject;
        failed.Detail.Should().Contain( "byte-equal" );
        failed.DiffSummary.Should().Contain( "extra text" );
    }
}

[Migration( 1L )]
public class MigrationA1 : Migration
{
    public override Task UpAsync( CancellationToken ct = default ) => Task.CompletedTask;
}

[Migration( 2L )]
public class MigrationA2 : Migration
{
    public override Task UpAsync( CancellationToken ct = default ) => Task.CompletedTask;
}

[Migration( 3L )]
public class MigrationA3 : Migration
{
    public override Task UpAsync( CancellationToken ct = default ) => Task.CompletedTask;
}
