namespace Hyperbee.Migrations.Providers.Sqlite.Squash;

/// <summary>
/// Classification of a single SQLite statement for squash codegen (per ADR-0019).
/// </summary>
public enum SqliteStatementKind : byte
{
    Unknown,

    // database header values: user_version, application_id
    Pragma,

    // schema-shape DDL
    CreateTable,
    CreateVirtualTable,
    CreateIndex,
    CreateUniqueIndex,
    CreateView,
    CreateTrigger,
    AlterTable,

    // DROP family: emitted for objects that exist before the squashed range and not after
    DropTable,
    DropIndex,
    DropView,
    DropTrigger,

    // writes to sqlite_sequence, which hold the AUTOINCREMENT high-water marks
    SetSequence
}
