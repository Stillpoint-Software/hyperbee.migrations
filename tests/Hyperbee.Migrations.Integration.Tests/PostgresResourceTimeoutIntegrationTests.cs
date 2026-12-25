//#define INTEGRATIONS
using Hyperbee.Migrations.Providers.Postgres.Resources;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Hyperbee.Migrations.Integration.Tests;

// Fixture for PostgresResourceRunner: it exists so Migration.VersionedName<T>
// resolves the embedded `sleep.sql`. The tests construct the runner directly, so
// UpAsync is never called. The profile tag keeps it out of every profile-less run,
// the same shape the other fixtures in this assembly use.
[Migration( 9201, null, null, true, "postgres-timeout-fixture" )]
public class PostgresTimeoutMigration : Migration
{
    public override Task UpAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
}

#if INTEGRATIONS

// The timeout a migration passes to PostgresResourceRunner has to reach Npgsql as
// the number of seconds it stands for. Only the server can show that: the statement
// has to outlive the timeout for a short one, and survive a long one.
//
// The runner had no tests at any tier, which is how `timeout.Value.Seconds` -- the
// seconds component, not the total -- shipped. A five-minute timeout arrived as 0,
// which Npgsql reads as no timeout at all.

[TestClass]
[DoNotParallelize]
// Gating (ADR-0031): the shared Postgres container from the assembly fixture, no
// Docker image build. The embedded statement sleeps for 3 seconds.
[TestCategory( "Gating" )]
public class PostgresResourceTimeoutIntegrationTests
{
    private static NpgsqlDataSource _dataSource;

    [ClassInitialize( InheritanceBehavior.None )]
    public static void ClassSetup( TestContext context ) =>
        _dataSource = NpgsqlDataSource.Create(
            Container.Postgres.PostgresTestContainer.Connection.ConnectionString );

    [ClassCleanup( InheritanceBehavior.None )]
    public static async Task ClassCleanup()
    {
        if ( _dataSource != null )
            await _dataSource.DisposeAsync();
    }

    private static PostgresResourceRunner<PostgresTimeoutMigration> BuildRunner() =>
        new( _dataSource, NullLogger<PostgresTimeoutMigration>.Instance );

    [TestMethod]
    [TestCategory( "Postgres" )]
    public async Task AllSqlFromAsync_keeps_a_timeout_that_exceeds_a_minute()
    {
        // 61 seconds has a seconds component of 1. Reading the component instead of
        // the total cancels a statement the caller allowed a full minute for.
        await BuildRunner().AllSqlFromAsync( TimeSpan.FromSeconds( 61 ) );
    }

    [TestMethod]
    [TestCategory( "Postgres" )]
    public async Task AllSqlFromAsync_applies_a_timeout_shorter_than_a_second()
    {
        // Npgsql counts whole seconds and reads 0 as no timeout, so a sub-second
        // timeout has to round up to 1 rather than truncate to 0.
        var ex = await Assert.ThrowsExactlyAsync<NpgsqlException>(
            async () => await BuildRunner().AllSqlFromAsync( TimeSpan.FromMilliseconds( 500 ) ) );

        // Npgsql reports a command timeout by breaking the connection, so the timeout
        // itself is the inner exception rather than the message.
        var timedOut = false;
        for ( Exception inner = ex; inner != null; inner = inner.InnerException )
            timedOut |= inner is TimeoutException
                || inner.Message.Contains( "timeout", StringComparison.OrdinalIgnoreCase );

        Assert.IsTrue( timedOut, $"expected a timeout, got: {ex}" );
    }
}

#endif
