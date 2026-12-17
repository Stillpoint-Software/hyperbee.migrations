// Compiled only into the netstandard2.1 build; the project file removes it from every
// other target. This assembly has no InternalsVisibleTo from Hyperbee.Migrations, so it
// cannot use the core's shims and carries the ones it calls. See
// src/Hyperbee.Migrations/NetstandardShims.cs for the conventions.

using System.Runtime.CompilerServices;

namespace Hyperbee.Migrations.Providers.OpenSearch.Squash;

/// <summary>Stands in for <c>ArgumentNullException.ThrowIfNull</c> (.NET 6).</summary>
internal static class ArgumentExceptionShims
{
    extension( ArgumentNullException )
    {
        public static void ThrowIfNull( object argument, [CallerArgumentExpression( nameof( argument ) )] string paramName = null )
        {
            if ( argument is null )
                throw new ArgumentNullException( paramName );
        }
    }
}

/// <summary>Stands in for <c>ValueTask.CompletedTask</c> (.NET 5): a default ValueTask is already completed.</summary>
internal static class ValueTaskShims
{
    extension( ValueTask )
    {
        public static ValueTask CompletedTask => default;
    }
}
