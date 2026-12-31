using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Hyperbee.Migrations.Providers.Sqlite;
using Hyperbee.Migrations.Tests.LongRun;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Tests.Providers.Sqlite;

[TestClass]
public class SqliteLongRunTests : LongRunTests
{
    private readonly string _folder = Directory.CreateTempSubdirectory( "hyperbee-longrun" ).FullName;

    [TestCleanup]
    public void Cleanup()
    {
        SqliteConnection.ClearAllPools();
        Directory.Delete( _folder, recursive: true );
    }

    private string ConnectionString( string run ) => $"Data Source={Path.Combine( _folder, run )}.db";

    // SQLite allows one writer, so the batches compete with the lock's renewal.
    protected override async Task RunBatchAsync( string run, CancellationToken cancellationToken )
    {
        await using ( var connection = new SqliteConnection( ConnectionString( run ) ) )
        {
            await connection.OpenAsync( cancellationToken );
            await using var transaction = connection.BeginTransaction();
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "CREATE TABLE IF NOT EXISTS batch (id INTEGER PRIMARY KEY); INSERT INTO batch DEFAULT VALUES;";
            await command.ExecuteNonQueryAsync( cancellationToken );
            await transaction.CommitAsync( cancellationToken );
        }

        // A renewal that finds the database busy tries again after 150 ms. A shorter pause than that
        // could keep it waiting until the lock expires, as it did on a machine with a busy disk.
        await Task.Delay( 200, cancellationToken );
    }

    protected override void Register( IServiceCollection services, string run, Action<MigrationOptions> configure )
    {
        services.AddSingleton( _ => new SqliteConnectionFactory( ConnectionString( run ) ) );
        services.AddSqliteMigrations( options =>
        {
            options.LockMaxLifetime = TimeSpan.FromSeconds( LockSeconds );
            configure( options );
        } );
    }
}
