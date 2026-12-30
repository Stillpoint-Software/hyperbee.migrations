namespace Hyperbee.Migrations;

public interface IMigrationConventions
{
    string GetRecordId( Migration migration );

    /// <summary>
    /// The version in an id that <see cref="GetRecordId"/> made, or null when the id is something
    /// else, such as a lock.
    /// </summary>
    /// <remarks>
    /// The runner calls this only when a squash names a migration that is no longer in the
    /// assembly, because the class that gave the id is gone. The default throws: reporting
    /// nothing would run a squash on a database that already has its migrations.
    /// </remarks>
    long? GetVersion( string recordId ) =>
        throw new NotSupportedException(
            $"A squash replaces migrations that are no longer in the assembly, and `{GetType().FullName}` cannot " +
            $"find their ledger rows. Implement {nameof( IMigrationConventions )}.{nameof( GetVersion )}." );
}
