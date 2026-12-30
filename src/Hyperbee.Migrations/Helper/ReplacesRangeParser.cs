namespace Hyperbee.Migrations.Helper;

/// <summary>
/// Parses the <see cref="MigrationAttribute.ReplacesRange"/> shorthand syntax
/// into its terms (per ADR-0019).
/// </summary>
/// <remarks>
/// Grammar: comma-separated terms; each term is either a single integer
/// (<c>1700</c>) or an inclusive <c>start-end</c> range (<c>1000-1500</c>).
/// Whitespace is ignored.
/// <para>
/// A range is not expanded here. Version numbers have gaps, so only the migrations in the
/// assembly can say which versions a range holds.
/// </para>
/// </remarks>
internal static class ReplacesRangeParser
{
    public static IReadOnlyList<(long Start, long End)> Parse( string input )
    {
        var result = new List<(long Start, long End)>();
        if ( string.IsNullOrWhiteSpace( input ) )
            return result;

        // Trim, then drop empties: the RemoveEmptyEntries | TrimEntries semantics,
        // spelled out because netstandard2.1 has no TrimEntries.
        var terms = input.Split( ',' ).Select( t => t.Trim() ).Where( t => t.Length > 0 );
        foreach ( var term in terms )
        {
            var dash = term.IndexOf( '-' );
            if ( dash < 0 )
            {
                if ( !long.TryParse( term, out var single ) )
                    throw new FormatException(
                        $"Invalid term '{term}' in ReplacesRange '{input}'. " +
                        "Expected a single integer or 'start-end' range." );
                result.Add( (single, single) );
                continue;
            }

            var leftText = term[..dash].Trim();
            var rightText = term[(dash + 1)..].Trim();

            if ( !long.TryParse( leftText, out var start ) || !long.TryParse( rightText, out var end ) )
                throw new FormatException(
                    $"Invalid range '{term}' in ReplacesRange '{input}'. " +
                    "Expected 'start-end' with integer endpoints." );

            if ( end < start )
                throw new FormatException(
                    $"Invalid range '{term}' in ReplacesRange '{input}': end ({end}) is less than start ({start})." );

            result.Add( (start, end) );
        }

        return result;
    }
}
