using System.Text.Json;
using FluentAssertions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace Hyperbee.Migrations.Cli.Tests;

// The CLI and a migration project share one process. When a provider brings a newer build of an
// assembly that .NET also ships, the CLI has to bring it too. If it does not, the process can load
// the two versions side by side, and the squash fails with a MissingMethodException.

[TestClass]
public class SharedFrameworkVersionTests
{
    // tests/<project>/bin/<configuration>/<framework>/
    private static readonly DirectoryInfo Bin = new( AppContext.BaseDirectory.TrimEnd( Path.DirectorySeparatorChar ) );
    private static readonly string Runners = Path.Combine( Bin.Parent!.Parent!.Parent!.Parent!.Parent!.FullName, "runners" );

    [TestMethod]
    [DataRow( "MongoDB" )]
    [DataRow( "OpenSearch" )]
    public void Cli_BringsEveryFrameworkAssembly_ThatAProviderUpgrades( string provider )
    {
        var cli = Packages( "Hyperbee.Migrations.Cli", "hyperbee-migrations" );
        var sample = Packages( $"samples/Hyperbee.Migrations.{provider}.Samples", $"Hyperbee.Migrations.{provider}.Samples" );
        var framework = Path.GetDirectoryName( typeof( object ).Assembly.Location )!;

        var upgraded = sample
            .Where( package => package.Value > Environment.Version )
            .Where( package => File.Exists( Path.Combine( framework, package.Key + ".dll" ) ) )
            .ToArray();

        foreach ( var (name, version) in upgraded )
            cli.GetValueOrDefault( name ).Should().Be( version, $"{provider} brings {name} {version}" );
    }

    // package name and version, from the .deps.json that the build wrote
    private static Dictionary<string, Version> Packages( string project, string assembly )
    {
        var path = Path.Combine( Runners, project, "bin", Bin.Parent!.Name, Bin.Name, assembly + ".deps.json" );
        using var document = JsonDocument.Parse( File.ReadAllText( path ) );

        return document.RootElement.GetProperty( "libraries" ).EnumerateObject()
            .Where( library => library.Value.GetProperty( "type" ).GetString() == "package" )
            .Select( library => library.Name.Split( '/' ) )
            .Where( parts => Version.TryParse( parts[1], out _ ) )
            .ToDictionary( parts => parts[0], parts => Version.Parse( parts[1] ) );
    }
}
