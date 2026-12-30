using System.Reflection;

namespace Hyperbee.Migrations.Squash;

/// <summary>
/// What every squash provider does the same way: apply part of the migrations, and find what a
/// range of them added.
/// </summary>
public static class SquashSnapshot
{
    /// <summary>Limits a run to the migrations up to and including a version.</summary>
    /// <remarks>
    /// The runner stops only at a migration that has exactly <see cref="MigrationOptions.ToVersion"/>,
    /// so this picks the version of a migration that the run meets. When there is none, the run
    /// only creates the ledger, which a new database also has before it reaches the squash.
    /// </remarks>
    public static void StopAt( MigrationOptions options, long version )
    {
        ArgumentNullException.ThrowIfNull( options );

        // the same scoping rule the runner applies when it discovers migrations
        var highest = options.Assemblies
            .SelectMany( assembly => assembly.GetTypes() )
            .Where( type => typeof( Migration ).IsAssignableFrom( type ) && !type.IsAbstract )
            .Select( type => type.GetCustomAttribute<MigrationAttribute>() )
            .Where( attribute => attribute != null && attribute.Version <= version )
            .Where( attribute => !attribute.Profiles.Any()
                || attribute.Profiles.Intersect( options.Profiles, StringComparer.OrdinalIgnoreCase ).Any() )
            .Select( attribute => (long?) attribute.Version )
            .Max();

        if ( highest == null )
            options.Assemblies = [];
        else
            options.ToVersion = highest.Value;
    }

    /// <summary>
    /// The statements of <paramref name="after"/> that are not in <paramref name="before"/>, in order.
    /// The ledger is in both, so it is never part of the result, whatever its name.
    /// </summary>
    /// <exception cref="MigrationException">
    /// A statement of <paramref name="before"/> is gone: the range changes or drops something that
    /// was there before it, and a squash can only add.
    /// </exception>
    public static IReadOnlyList<string> Added( IReadOnlyList<string> before, IReadOnlyList<string> after )
    {
        ArgumentNullException.ThrowIfNull( before );
        ArgumentNullException.ThrowIfNull( after );

        var gone = before.Except( after, StringComparer.Ordinal ).ToArray();
        if ( gone.Length > 0 )
            throw new MigrationException(
                "The range changes or drops something that an earlier migration created, and the squash can only add. " +
                "Start the range at or before the migration that created it. It was defined by: " +
                string.Join( " | ", gone.Take( 5 ).Select( Shorten ) ) +
                (gone.Length > 5 ? $" | and {gone.Length - 5} more" : "") );

        return after.Except( before, StringComparer.Ordinal ).ToArray();

        static string Shorten( string statement ) =>
            statement[..Math.Min( 120, statement.Length )].Replace( '\n', ' ' );
    }

    /// <summary>Writes statements as a script, one blank line apart. Empty when there are none.</summary>
    public static string ToScript( IEnumerable<string> statements )
    {
        var script = string.Join( "\n\n", statements.Select( statement => statement + ";" ) );
        return script.Length == 0 ? script : script + "\n";
    }
}
