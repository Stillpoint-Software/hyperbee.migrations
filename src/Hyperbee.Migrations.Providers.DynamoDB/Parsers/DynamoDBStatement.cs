using System.Text.RegularExpressions;
using Hyperbee.Migrations.Resources;

namespace Hyperbee.Migrations.Providers.DynamoDB.Parsers;

public enum DynamoDBStatementType
{
    CreateTable,
    UpdateTable,
    DropTable,
    UpdateTimeToLive,
    PartiQL
}

/// <summary>One statement of a <c>.pql</c> script.</summary>
/// <param name="Type">What the statement does.</param>
/// <param name="TableName">The table; <c>null</c> for PartiQL, which names it itself.</param>
/// <param name="Body">The JSON parameters, or the whole statement for PartiQL.</param>
public sealed record DynamoDBStatement( DynamoDBStatementType Type, string TableName, string Body );

/// <summary>
/// Reads <c>.pql</c> scripts. DynamoDB has a statement language for items (PartiQL) but none
/// for tables, so table statements name the operation and carry the parameters of the matching
/// AWS API call as JSON:
/// <code>
/// CREATE TABLE users { "KeySchema": [ ... ], ... };
/// UPDATE TABLE users { "GlobalSecondaryIndexUpdates": [ ... ] };
/// UPDATE TIME TO LIVE users { "AttributeName": "expires", "Enabled": true };
/// DROP TABLE users;
/// </code>
/// </summary>
public static class DynamoDBStatementParser
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant;

    private static readonly Regex TableStatement = new(
        @"^(?<verb>CREATE\s+TABLE|UPDATE\s+TABLE|DROP\s+TABLE|UPDATE\s+TIME\s+TO\s+LIVE)\s+(?<quote>""?)(?<table>[a-z0-9_.\-]{3,255})\k<quote>\s*(?<body>\{.*\})?$",
        Options );

    private static readonly Regex PartiQLStatement = new( @"^(INSERT|UPDATE|DELETE)\s", Options );
    private static readonly Regex TableVerb = new( @"^(CREATE|UPDATE|DROP)\s+(TABLE|TIME)\s", Options );

    public static IReadOnlyList<DynamoDBStatement> ParseScript( string script ) =>
        ScriptStatementSplitter.Split( script ).Select( ParseStatement ).ToArray();

    public static DynamoDBStatement ParseStatement( string statement )
    {
        if ( statement == null )
            throw new ArgumentNullException( nameof( statement ) );

        var text = statement.Trim();
        var match = TableStatement.Match( text );

        if ( match.Success )
        {
            var type = Regex.Replace( match.Groups["verb"].Value, @"\s+", " " ).ToUpperInvariant() switch
            {
                "CREATE TABLE" => DynamoDBStatementType.CreateTable,
                "UPDATE TABLE" => DynamoDBStatementType.UpdateTable,
                "DROP TABLE" => DynamoDBStatementType.DropTable,
                _ => DynamoDBStatementType.UpdateTimeToLive
            };

            if ( match.Groups["body"].Success == (type != DynamoDBStatementType.DropTable) )
                return new DynamoDBStatement( type, match.Groups["table"].Value, match.Groups["body"].Success ? match.Groups["body"].Value : null );
        }
        else if ( PartiQLStatement.IsMatch( text ) && !TableVerb.IsMatch( text ) )
        {
            return new DynamoDBStatement( DynamoDBStatementType.PartiQL, null, text );
        }

        throw new MigrationException(
            "Not a statement this provider can run. Use CREATE TABLE name { ... }, UPDATE TABLE name { ... }, " +
            "UPDATE TIME TO LIVE name { ... }, DROP TABLE name, or a PartiQL INSERT, UPDATE or DELETE. " +
            $"The statement starts with: {text.Substring( 0, Math.Min( 80, text.Length ) )}" );
    }
}
