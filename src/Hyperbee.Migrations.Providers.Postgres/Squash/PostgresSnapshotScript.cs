using System.Text.RegularExpressions;
using Hyperbee.Migrations.Squash;

namespace Hyperbee.Migrations.Providers.Postgres.Squash;

/// <summary>Writes the script that takes one snapshot to another.</summary>
internal static class PostgresSnapshotScript
{
    private static readonly Regex CreatesRoutine = new(
        @"^CREATE\s+(?:OR\s+REPLACE\s+)?(?:FUNCTION|PROCEDURE)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled );

    /// <exception cref="MigrationException">The range changes or drops something that was there before it.</exception>
    public static string Difference( SnapshotCaptureResult before, SnapshotCaptureResult after )
    {
        var added = SquashSnapshot.Added(
            PostgresSnapshotCanonicalizer.Statements( before.DumpText ),
            PostgresSnapshotCanonicalizer.Statements( after.DumpText ) ).ToList();

        added.AddRange( SequencePositions( before, after ) );

        // pg_dump turns this check off too: a function can name a table that comes later.
        if ( added.Any( statement => CreatesRoutine.IsMatch( statement ) ) )
        {
            added.Insert( 0, "SET check_function_bodies = false" );
            added.Add( "RESET check_function_bodies" );
        }

        return SquashSnapshot.ToScript( added );
    }

    private static IEnumerable<string> SequencePositions( SnapshotCaptureResult before, SnapshotCaptureResult after ) =>
        (after.SequenceLastValues ?? new Dictionary<string, long>())
            .Where( sequence => before.SequenceLastValues == null
                || !before.SequenceLastValues.TryGetValue( sequence.Key, out var position )
                || position != sequence.Value )
            .OrderBy( sequence => sequence.Key, StringComparer.Ordinal )
            .Select( sequence => $"SELECT setval('{sequence.Key.Replace( "'", "''" )}', {sequence.Value}, true)" );
}
