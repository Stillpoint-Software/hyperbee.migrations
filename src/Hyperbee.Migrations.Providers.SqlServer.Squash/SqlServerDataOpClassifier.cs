using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>Tells T-SQL that writes rows from T-SQL that changes the schema (ADR-0019).</summary>
public sealed class SqlServerDataOpClassifier : IDataOpClassifier
{
    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.Singleline | RegexOptions.CultureInvariant;

    // T-SQL does not need INTO or FROM. In `ON DELETE CASCADE`, `AFTER INSERT` and
    // `GRANT UPDATE ON`, the same words write nothing.
    private static readonly Regex Write = new(
        @"(?<!\b(ON|AFTER|FOR|OF)\s+)\b(?<verb>" +
        @"INSERT\s+(INTO\s|(TOP\s*\([^)]*\)\s*)?\S+\s*(\(|VALUES\b|SELECT\b|DEFAULT\b|EXEC))" +
        @"|UPDATE\s+(TOP\s*\([^)]*\)\s*)?\S+\s+(WITH\s*\([^)]*\)\s*)?SET\b" +
        @"|DELETE\s+(TOP\s*\([^)]*\)\s*)?(FROM\s|\S+\s+(WHERE|OUTPUT|FROM)\b)" +
        @"|(?-i:DELETE)\s+[\w\[\].#]+\s*;?\s*$" +
        @"|MERGE\s+\S.*\bUSING\b" +
        @"|TRUNCATE\s+TABLE\b" +
        @"|BULK\s+INSERT\b" +
        @"|SELECT\s.*\sINTO\s+[\w\[#].*\sFROM\b)",
        Options );

    // The statements in it run when it is called.
    private static readonly Regex Module = new( @"^\s*(CREATE|ALTER)\s+(OR\s+ALTER\s+)?(PROC|PROCEDURE|FUNCTION|TRIGGER|VIEW)\b", Options );

    private static readonly Regex Schema = new(
        @"^\s*(CREATE|ALTER|DROP|GRANT|DENY|REVOKE|SET|ENABLE|DISABLE|EXEC(UTE)?\s+(sys\.)?sp_(rename|\w*extendedproperty|addrolemember))\b", Options );

    private static readonly Regex Volatile = new(
        @"\b(GETDATE|GETUTCDATE|SYSDATETIME|SYSUTCDATETIME|SYSDATETIMEOFFSET|NEWID|NEWSEQUENTIALID|RAND|CRYPT_GEN_RANDOM|HOST_NAME|SUSER_SNAME|SUSER_NAME)\s*\(" +
        @"|\b(CURRENT_TIMESTAMP)\b", Options );

    public DataOpClassification Classify( string statementOrCallSite )
    {
        ArgumentNullException.ThrowIfNull( statementOrCallSite );

        var isDataOp = Verb( statementOrCallSite ) != null;
        var isUnclassified = !isDataOp && !Schema.IsMatch( statementOrCallSite );

        // In a default or a procedure such a call runs later, as it did before the squash.
        var calls = isDataOp
            ? Volatile.Matches( statementOrCallSite )
                .Select( match => (match.Groups[1].Success ? match.Groups[1] : match.Groups[2]).Value.ToUpperInvariant() )
                .Distinct().Order( StringComparer.Ordinal ).ToArray()
            : [];

        return new DataOpClassification(
            IsDataOp: isDataOp,
            RequiresPreservation: isDataOp,
            IsUnclassified: isUnclassified,
            RequiresAnnotation: isDataOp || isUnclassified,
            EmissionHint: calls.Length > 0 ? $"non-deterministic call(s): {string.Join( ", ", calls )}" : null );
    }

    // The word that writes rows, or null.
    internal static string Verb( string sql )
    {
        if ( Module.IsMatch( sql ) )
            return null;

        var match = Write.Match( sql );
        if ( !match.Success )
            return null;

        var word = Regex.Match( match.Groups["verb"].Value, @"^\w+" ).Value.ToUpperInvariant();
        return word == "SELECT" ? "SELECT INTO" : word;
    }
}
