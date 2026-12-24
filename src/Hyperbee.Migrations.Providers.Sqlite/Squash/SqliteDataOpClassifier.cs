using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// SQLite-flavored <see cref="IDataOpClassifier"/>. Classifies a statement as a data op,
/// a structural op, or unclassified (default-deny per ADR-0019 A8), and names the calls in
/// it that return something different on every run.
/// </summary>
/// <remarks>
/// SQLite reads the clock two ways that look nothing like a function named <c>now()</c>:
/// the bare keywords <c>CURRENT_TIMESTAMP</c>, <c>CURRENT_DATE</c> and
/// <c>CURRENT_TIME</c>, and a date function given the string <c>'now'</c> or, equally, no
/// time value at all.
/// </remarks>
public sealed class SqliteDataOpClassifier : IDataOpClassifier
{
    private const RegexOptions Opts = RegexOptions.IgnoreCase | RegexOptions.Compiled;

    private static readonly Regex DmlVerb = new(
        @"^(?:INSERT\s|REPLACE\s+INTO\s|UPDATE\s|DELETE\s+FROM\s|" +
        @"CREATE\s+(?:TEMP(?:ORARY)?\s+)?TABLE\s+(?:IF\s+NOT\s+EXISTS\s+)?[^\s(]+\s+AS\s|" +
        @"WITH\s.*?\)\s*(?:INSERT|REPLACE|UPDATE|DELETE)\s)",
        Opts | RegexOptions.Singleline );

    private static readonly Regex DdlVerb = new(
        @"^(?:CREATE\s+(?:TEMP(?:ORARY)?\s+)?(?:TABLE|VIRTUAL\s+TABLE|UNIQUE\s+INDEX|INDEX|VIEW|TRIGGER)|" +
        @"ALTER\s+TABLE|DROP\s+(?:TABLE|INDEX|VIEW|TRIGGER)|PRAGMA)\s",
        Opts );

    private static readonly Regex ClockKeyword = new(
        @"\b(current_timestamp|current_date|current_time)\b", Opts );

    private static readonly Regex VolatileFunction = new(
        @"\b(random|randomblob|last_insert_rowid|changes|total_changes)\s*\(", Opts );

    // date( 'now', ... ), date(), and strftime( '%s' ): all three read the clock
    private static readonly Regex ClockFunction = new(
        @"\b(date|time|datetime|julianday|unixepoch|strftime|timediff)\s*\(" +
        @"(?:\s*\)|\s*'[^']*%[^']*'\s*\)|[^()]*'now')", Opts );

    public DataOpClassification Classify( string statementOrCallSite )
    {
        ArgumentNullException.ThrowIfNull( statementOrCallSite );

        var hits = ScanNonDeterminism( statementOrCallSite );
        var emissionHint = hits.Length > 0
            ? $"non-deterministic call(s) detected: {string.Join( ", ", hits )}"
            : null;

        // a trailing space lets a verb at the very end of the text match its \s
        var head = SqliteLexer.TrimLeading( statementOrCallSite ) + " ";

        var isDataOp = DmlVerb.IsMatch( head );
        var isUnclassified = !isDataOp && !DdlVerb.IsMatch( head );

        return new DataOpClassification(
            IsDataOp: isDataOp,
            RequiresPreservation: isDataOp,
            IsUnclassified: isUnclassified,
            RequiresAnnotation: isUnclassified || emissionHint != null,
            EmissionHint: emissionHint );
    }

    /// <summary>
    /// The non-deterministic calls in <paramref name="statement"/>, sorted by name; empty
    /// when it is deterministic.
    /// </summary>
    public static string[] ScanNonDeterminism( string statement )
    {
        if ( string.IsNullOrEmpty( statement ) )
            return [];

        var hits = new SortedSet<string>( StringComparer.Ordinal );

        foreach ( var pattern in new[] { ClockKeyword, VolatileFunction, ClockFunction } )
        {
            foreach ( Match m in pattern.Matches( statement ) )
                hits.Add( m.Groups[1].Value.ToLowerInvariant() );
        }

        return hits.ToArray();
    }
}
