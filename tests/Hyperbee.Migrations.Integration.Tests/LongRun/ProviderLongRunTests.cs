using Couchbase;
using Couchbase.Extensions.DependencyInjection;
using Hyperbee.Migrations.Integration.Tests.Container.Aerospike;
using Hyperbee.Migrations.Integration.Tests.Container.Couchbase;
using Hyperbee.Migrations.Integration.Tests.Container.MongoDb;
using Hyperbee.Migrations.Integration.Tests.Container.OpenSearch;
using Hyperbee.Migrations.Integration.Tests.Container.Postgres;
using Hyperbee.Migrations.Providers.Aerospike;
using Hyperbee.Migrations.Providers.Couchbase;
using Hyperbee.Migrations.Providers.MongoDB;
using Hyperbee.Migrations.Providers.OpenSearch;
using Hyperbee.Migrations.Providers.Postgres;
using Hyperbee.Migrations.Tests.LongRun;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hyperbee.Migrations.Integration.Tests.LongRun;

#if INTEGRATIONS

// LockMaxLifetime has no effect on three of the providers. It is set to prove that.
#pragma warning disable CS0618

[TestClass]
// Gating (ADR-0031): the shared container, no image build, seconds to run.
[TestCategory( "Gating" )]
public class PostgresLongRunTests : LongRunTests
{
    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( _ => Npgsql.NpgsqlDataSource.Create( PostgresTestContainer.Connection.ConnectionString + ";Password=test" ) );
        services.AddPostgresMigrations( options =>
        {
            options.SchemaName = run;
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}

[TestClass]
// Gating (ADR-0031): the shared container, no image build, seconds to run.
[TestCategory( "Gating" )]
public class MongoDBLongRunTests : LongRunTests
{
    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( MongoDbTestContainer.Client );
        services.AddMongoDBMigrations( options =>
        {
            options.DatabaseName = "migration";
            options.CollectionName = run;
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}

[TestClass]
// Gating (ADR-0031): the shared container, no image build, seconds to run.
[TestCategory( "Gating" )]
public class AerospikeLongRunTests : LongRunTests
{
    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( AerospikeTestContainer.AsyncClient );
        services.AddAerospikeMigrations( options =>
        {
            options.MigrationSet = run;
            options.LockExpireInterval = TimeSpan.FromSeconds( LockSeconds );
            options.LockRenewInterval = TimeSpan.FromSeconds( LockSeconds / 4.0 );
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}

[TestClass]
// Gating (ADR-0031): the shared container, no image build, seconds to run.
[TestCategory( "Gating" )]
public class OpenSearchLongRunTests : LongRunTests
{
    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( OpenSearchTestContainer.Client );
        services.AddOpenSearchMigrations( options =>
        {
            options.LedgerIndex = run;
            options.LockIndex = $"{run}-lock";
            options.LockStaleAfter = TimeSpan.FromSeconds( LockSeconds - 0.1 );
            options.LockRenewInterval = TimeSpan.FromSeconds( LockSeconds / 4.0 );
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}

[TestClass]
// LocalOnly (ADR-0031): starts its own Couchbase, as the other Couchbase tests do.
[TestCategory( "LocalOnly" )]
public class CouchbaseLongRunTests : LongRunTests
{
    private static IsolatedCouchbaseContainer _container;

    [ClassInitialize( InheritanceBehavior.None )]
    public static async Task ClassSetup( TestContext context ) =>
        _container = await IsolatedCouchbaseContainer.StartAsync( CancellationToken.None );

    [ClassCleanup( InheritanceBehavior.None )]
    public static async Task ClassCleanup()
    {
        if ( _container != null )
            await _container.DisposeAsync();
    }

    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        var options = new CouchbaseMigrationOptions( new DefaultMigrationActivator( services.BuildServiceProvider() ) )
        {
            BucketName = _container.BucketName,
            ScopeName = "_default",
            CollectionName = "_default",
            LockName = run,
            LockExpireInterval = TimeSpan.FromSeconds( LockSeconds ),
            LockRenewInterval = TimeSpan.FromSeconds( LockSeconds / 4.0 ),
            LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds ),
            Conventions = new RunConventions( run )
        };
        configure( options );

        services.AddSingleton<MigrationOptions>( options );
        services.AddSingleton<IMigrationRecordStore>( new ReadyStore( new CouchbaseRecordStore(
            new FixedClusterProvider( _container.ClusterHandle ), options, null, null, NullLogger<CouchbaseRecordStore>.Instance ) ) );
    }

    // The collection is shared by all runs, so the run goes into the record id.
    private sealed class RunConventions( string run ) : IMigrationConventions
    {
        private readonly DefaultMigrationConventions _inner = new();
        public string GetRecordId( Migration migration ) => $"{run}.{_inner.GetRecordId( migration )}";
    }

    // The container has created everything that InitializeAsync would.
    private sealed class ReadyStore( IMigrationRecordStore inner ) : IMigrationRecordStore
    {
        public Task InitializeAsync( CancellationToken cancellationToken = default ) => Task.CompletedTask;
        public Task<IDisposable> CreateLockAsync() => inner.CreateLockAsync();
        public Task<bool> ExistsAsync( string recordId ) => inner.ExistsAsync( recordId );
        public Task<MigrationRecord> ReadAsync( string recordId ) => inner.ReadAsync( recordId );
        public Task DeleteAsync( string recordId ) => inner.DeleteAsync( recordId );
        public Task WriteAsync( string recordId ) => inner.WriteAsync( recordId );
        public Task<WriteOutcome> WriteAsync( MigrationRecord record, WritePrecondition precondition, CancellationToken cancellationToken ) =>
            inner.WriteAsync( record, precondition, cancellationToken );
    }

    private sealed class FixedClusterProvider( ICluster cluster ) : IClusterProvider
    {
        public ValueTask<ICluster> GetClusterAsync() => new( cluster );
        public ValueTask DisposeAsync() => default;
        public void Dispose() { }
    }
}

#endif
