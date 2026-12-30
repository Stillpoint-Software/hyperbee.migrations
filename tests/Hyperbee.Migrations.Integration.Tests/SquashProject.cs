using System.Reflection;
using System.Runtime.Loader;
using Hyperbee.Migrations.Squash;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Hyperbee.Migrations.Integration.Tests;

#if INTEGRATIONS

// Builds what a user adds to a project for a generated squash: a migration that replaces the
// originals, with the script embedded beside it.
internal static class SquashProject
{
    public static Type Compile( SquashGenerationResult.Generated squash, long version, string profile, string file, Type resourceRunner, string call )
    {
        var source = $$"""
            using System.Threading;
            using System.Threading.Tasks;

            namespace Squashed;

            [Hyperbee.Migrations.Migration( {{version}}, null, null, true, "{{profile}}", Replaces = new long[] { {{string.Join( ", ", squash.Replaces )}} } )]
            public class Squash( {{resourceRunner.FullName!.Split( '`' )[0]}}<Squash> runner ) : Hyperbee.Migrations.Migration
            {
                public override Task UpAsync( CancellationToken cancellationToken = default ) => runner.{{call}};
            }
            """;

        var references = ( (string) AppContext.GetData( "TRUSTED_PLATFORM_ASSEMBLIES" ) )!.Split( Path.PathSeparator )
            .Append( typeof( Migration ).Assembly.Location )
            .Append( resourceRunner.Assembly.Location )
            .DistinctBy( Path.GetFileName )
            .Select( path => MetadataReference.CreateFromFile( path ) );

        var compilation = CSharpCompilation.Create(
            $"Squashed{Guid.NewGuid():N}",
            [CSharpSyntaxTree.ParseText( source )],
            references,
            new CSharpCompilationOptions( OutputKind.DynamicallyLinkedLibrary ) );

        // The name that MSBuild gives {version}-Squash\{file}.
        var script = new ResourceDescription(
            $"Squashed._{version}_Squash.{file}", () => new MemoryStream( System.Text.Encoding.UTF8.GetBytes( squash.Content ) ), isPublic: true );

        using var assembly = new MemoryStream();
        var result = compilation.Emit( assembly, manifestResources: [script] );
        Assert.IsTrue( result.Success, string.Join( "\n", result.Diagnostics ) );

        assembly.Position = 0;
        return AssemblyLoadContext.GetLoadContext( Assembly.GetExecutingAssembly() )!.LoadFromStream( assembly ).GetType( "Squashed.Squash", throwOnError: true );
    }
}

#endif
