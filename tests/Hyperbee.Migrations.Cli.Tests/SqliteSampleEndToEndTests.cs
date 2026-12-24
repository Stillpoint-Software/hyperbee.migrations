using System.Diagnostics;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Cli.Tests;

// The standalone runner and the CLI as child processes, against the SQLite sample. They
// cover what only a real process shows: exit codes, argument parsing, and loading a
// provider and its native library out of a migration project's build output. The other
// providers need a container for this and run it on demand; SQLite runs it on every build.

[TestClass]
public class SqliteSampleEndToEndTests
{
    private string _directory = null!;
    private string Database => Path.Combine( _directory, "app.db" );

    [TestInitialize]
    public void Setup()
    {
        _directory = Path.Combine( Path.GetTempPath(), "hbm-sqlite-e2e-" + Guid.NewGuid().ToString( "N" ) );
        Directory.CreateDirectory( _directory );
    }

    [TestCleanup]
    public void Cleanup() => Directory.Delete( _directory, recursive: true );

    [TestMethod]
    public async Task Runner_AppliesTheSample_ThenHasNothingToDo()
    {
        var first = await RunnerAsync( "--file", SampleAssembly, "--connection", $"Data Source={Database}" );
        first.ExitCode.Should().Be( 0, first.Output );
        first.Output.Should().Contain( "Executed 3 migrations" );

        var second = await RunnerAsync( "-f", SampleAssembly, "-cs", $"Data Source={Database}" );
        second.ExitCode.Should().Be( 0, second.Output );
        second.Output.Should().Contain( "Executed 0 migrations" );
    }

    [TestMethod]
    public async Task Runner_FailedMigration_ExitsWithOne()
    {
        // a file that is not a database
        await File.WriteAllTextAsync( Database, new string( 'x', 4096 ) );

        var result = await RunnerAsync( "--file", SampleAssembly, "--connection", $"Data Source={Database}" );

        result.ExitCode.Should().Be( 1, result.Output );
    }

    [TestMethod]
    public async Task Runner_WithoutAConnection_SaysHowToSetOne()
    {
        var result = await RunnerAsync( "--file", SampleAssembly );

        result.ExitCode.Should().Be( 1, result.Output );
        result.Output.Should().Contain( "--connection" );
    }

    [TestMethod]
    public async Task Cli_SquashesTheSample()
    {
        await RunnerAsync( "--file", SampleAssembly, "--connection", $"Data Source={Database}" );

        var manifest = Path.Combine( _directory, "fleet.yml" );
        await File.WriteAllTextAsync( manifest,
            $"""
            fleet:
              - name: local
                connection: "Data Source={Database.Replace( '\\', '/' )}"
                topology:
                  table-name: migration_ledger
            """ );

        var output = Path.Combine( _directory, "out" );
        var result = await CliAsync(
            "squash",
            "--provider", "sqlite",
            "--connection", $"Data Source={Database}",
            "--range", "1000-3000",
            "--name", "Squash_3000",
            "--assembly", SampleAssembly,
            "--scan-source", SampleSource,
            "--fleet-manifest", manifest,
            "--output", output );

        result.ExitCode.Should().Be( 0, result.Output );
        result.Output.Should().Contain( "local: last-applied=3000" );

        var body = await File.ReadAllTextAsync( Path.Combine( output, "Squash_3000.sql" ) );
        body.Should().Contain( "CREATE TABLE users" ).And.Contain( "CREATE TRIGGER trg_products_price" ).And.NotContain( "migration_ledger" );
        (await File.ReadAllTextAsync( Path.Combine( output, "Squash_3000.metadata.json" ) )).Should().Contain( "\"sqlite\"" );
        (await File.ReadAllTextAsync( Path.Combine( output, "Squash_3000.summary.md" ) )).Should().Contain( "[Data] users" );
    }

    // ---- helpers ------------------------------------------------------------

    // tests/<project>/bin/<configuration>/<framework>/
    private static readonly DirectoryInfo Bin = new( AppContext.BaseDirectory.TrimEnd( Path.DirectorySeparatorChar ) );
    private static readonly string Framework = Bin.Name;
    private static readonly string Configuration = Bin.Parent!.Name;
    private static readonly string Runners = Path.Combine( Bin.Parent!.Parent!.Parent!.Parent!.Parent!.FullName, "runners" );

    private static readonly string SampleSource = Path.Combine( Runners, "samples", "Hyperbee.Migrations.Sqlite.Samples" );
    private static readonly string SampleAssembly = Built( SampleSource, "Hyperbee.Migrations.Sqlite.Samples.dll" );

    private static string Built( string project, string file ) => Path.Combine( project, "bin", Configuration, Framework, file );

    private Task<(int ExitCode, string Output)> RunnerAsync( params string[] args ) =>
        RunAsync( Path.Combine( Runners, "Hyperbee.MigrationRunner.Sqlite" ), "Hyperbee.MigrationRunner.Sqlite.dll", args );

    private Task<(int ExitCode, string Output)> CliAsync( params string[] args ) =>
        RunAsync( Path.Combine( Runners, "Hyperbee.Migrations.Cli" ), "hyperbee-migrations.dll", args );

    private async Task<(int ExitCode, string Output)> RunAsync( string project, string file, string[] args )
    {
        var assembly = Built( project, file );

        // The runner reads its settings from the working directory, and logs there.
        var settings = Path.Combine( Path.GetDirectoryName( assembly )!, "appsettings.json" );
        if ( File.Exists( settings ) )
            File.Copy( settings, Path.Combine( _directory, "appsettings.json" ), overwrite: true );

        var start = new ProcessStartInfo( "dotnet" )
        {
            WorkingDirectory = _directory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        start.ArgumentList.Add( assembly );
        foreach ( var arg in args )
            start.ArgumentList.Add( arg );

        using var process = Process.Start( start )!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();

        using var timeout = new CancellationTokenSource( TimeSpan.FromMinutes( 2 ) );
        try
        {
            await process.WaitForExitAsync( timeout.Token );
        }
        catch ( OperationCanceledException )
        {
            process.Kill( entireProcessTree: true );
            throw new TimeoutException( $"{file} did not exit.\n{await stdout}\n{await stderr}" );
        }

        return (process.ExitCode, await stdout + await stderr);
    }
}
