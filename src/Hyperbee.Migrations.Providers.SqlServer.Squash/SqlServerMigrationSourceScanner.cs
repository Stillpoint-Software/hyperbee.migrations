using Hyperbee.Migrations.Squash;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>
/// Reads migration source and names the classes that write rows, or that give a different
/// result on every run, without <c>[DataMigration]</c> or <c>[StructuralOnly]</c> (ADR-0019).
/// </summary>
public static class SqlServerMigrationSourceScanner
{
    private static readonly HashSet<string> NonDeterministicMembers = new( StringComparer.Ordinal )
    {
        "DateTime.Now", "DateTime.UtcNow", "DateTime.Today",
        "DateTimeOffset.Now", "DateTimeOffset.UtcNow",
        "Guid.NewGuid", "Random.Shared",
        "Environment.MachineName", "Environment.UserName", "Environment.ProcessId",
        "Stopwatch.GetTimestamp", "Activity.Current"
    };

    public static IReadOnlyList<MigrationSourceVerdict> Scan( string sourceDirectory )
    {
        if ( !Directory.Exists( sourceDirectory ) )
            throw new DirectoryNotFoundException( $"The source directory `{sourceDirectory}` does not exist." );

        return Directory.EnumerateFiles( sourceDirectory, "*.cs", SearchOption.AllDirectories )
            .Where( file => !Path.GetRelativePath( sourceDirectory, file ).Split( '\\', '/' ).Any( part => part is "bin" or "obj" ) )
            .SelectMany( file => ScanSource( File.ReadAllText( file ), file ) )
            .ToArray();
    }

    internal static IEnumerable<MigrationSourceVerdict> ScanSource( string source, string filePath ) =>
        CSharpSyntaxTree.ParseText( source ).GetRoot()
            .DescendantNodes()
            .OfType<ClassDeclarationSyntax>()
            .Select( declaration => Judge( declaration, filePath ) );

    private static MigrationSourceVerdict Judge( ClassDeclarationSyntax declaration, string filePath )
    {
        var attributes = declaration.AttributeLists
            .SelectMany( list => list.Attributes )
            .Select( attribute => attribute.Name.ToString().Split( '.' )[^1] )
            .Select( name => name.EndsWith( "Attribute", StringComparison.Ordinal ) ? name[..^"Attribute".Length] : name )
            .ToArray();

        // SqlBulkCopy writes rows without T-SQL.
        var calls = declaration.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Where( access => access.Name.Identifier.ValueText is "WriteToServer" or "WriteToServerAsync" )
            .Select( _ => "SqlBulkCopy" );

        var statements = declaration.DescendantNodes().OfType<ExpressionSyntax>()
            .Select( TextOf )
            .Where( text => text != null )
            .Select( SqlServerDataOpClassifier.Verb )
            .Where( verb => verb != null );

        var members = declaration.DescendantNodes().OfType<MemberAccessExpressionSyntax>()
            .Select( access => $"{access.Expression.ToString().Split( '.' )[^1]}.{access.Name.Identifier.ValueText}" )
            .Where( NonDeterministicMembers.Contains );

        var randoms = declaration.DescendantNodes().OfType<ObjectCreationExpressionSyntax>()
            .Where( creation => creation.Type.ToString() == "Random" && creation.ArgumentList is null or { Arguments.Count: 0 } )
            .Select( _ => "new Random()" );

        var dataOps = Distinct( calls.Concat( statements ) );
        var nonDeterminism = Distinct( members.Concat( randoms ) );

        return new MigrationSourceVerdict
        {
            FilePath = filePath,
            ClassName = declaration.Identifier.ValueText,
            RequiresAnnotation = attributes.Contains( "Migration" )
                && (dataOps.Length > 0 || nonDeterminism.Length > 0)
                && !attributes.Contains( "DataMigration" )
                && !attributes.Contains( "StructuralOnly" ),
            DataOpHits = dataOps,
            NonDeterminismHits = nonDeterminism
        };
    }

    // A name stands in for each value of an interpolated string.
    private static string TextOf( ExpressionSyntax expression ) => expression switch
    {
        LiteralExpressionSyntax literal when literal.Token.Value is string text => text,
        InterpolatedStringExpressionSyntax interpolated => string.Concat(
            interpolated.Contents.Select( part => part is InterpolatedStringTextSyntax text ? text.TextToken.ValueText : "x" ) ),
        _ => null
    };

    private static string[] Distinct( IEnumerable<string> hits ) =>
        hits.Distinct( StringComparer.Ordinal ).OrderBy( hit => hit, StringComparer.Ordinal ).ToArray();
}
