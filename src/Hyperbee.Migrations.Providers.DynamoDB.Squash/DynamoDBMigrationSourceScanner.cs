using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Hyperbee.Migrations.Providers.DynamoDB.Squash;

/// <summary>
/// Reads migration source and names the classes that write items, or that give a different
/// result on every run, without <c>[DataMigration]</c> or <c>[StructuralOnly]</c> (ADR-0019).
/// </summary>
public static class DynamoDBMigrationSourceScanner
{
    // Methods of the AWS client, of its document and object models, and of the resource runner.
    private static readonly HashSet<string> WriteMethods = new( StringComparer.Ordinal )
    {
        "PutItem", "UpdateItem", "DeleteItem", "BatchWriteItem", "TransactWriteItems",
        "ExecuteStatement", "BatchExecuteStatement", "ExecuteTransaction",
        "Save", "Delete", "CreateBatchWrite", "CreateTransactWrite", "DocumentsFrom"
    };

    private static readonly Regex PartiQLWrite = new(
        @"\b(INSERT\s+INTO|UPDATE\s+""[^""]+""|DELETE\s+FROM)\s", RegexOptions.IgnoreCase | RegexOptions.Compiled );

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

        var calls = declaration.DescendantNodes().OfType<InvocationExpressionSyntax>()
            .Select( call => (call.Expression as MemberAccessExpressionSyntax)?.Name.Identifier.ValueText )
            .Where( method => method != null && WriteMethods.Contains( WithoutAsync( method ) ) );

        var statements = declaration.DescendantTokens()
            .Where( token => token.IsKind( SyntaxKind.StringLiteralToken )
                || token.IsKind( SyntaxKind.SingleLineRawStringLiteralToken )
                || token.IsKind( SyntaxKind.MultiLineRawStringLiteralToken )
                || token.IsKind( SyntaxKind.InterpolatedStringTextToken ) )
            .SelectMany( token => PartiQLWrite.Matches( token.ValueText ).Cast<Match>() )
            .Select( match => match.Value.Trim().Split( ' ', '\n', '\t' )[0].ToUpperInvariant() );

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

    private static string WithoutAsync( string method ) =>
        method.EndsWith( "Async", StringComparison.Ordinal ) ? method[..^"Async".Length] : method;

    private static string[] Distinct( IEnumerable<string> hits ) =>
        hits.Distinct( StringComparer.Ordinal ).OrderBy( hit => hit, StringComparer.Ordinal ).ToArray();
}
