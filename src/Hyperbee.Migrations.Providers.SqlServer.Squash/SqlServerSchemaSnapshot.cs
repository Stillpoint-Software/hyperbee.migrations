using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.SqlServer.Dac;

namespace Hyperbee.Migrations.Providers.SqlServer.Squash;

/// <summary>The schema of a scratch database, as a DacFx package, and its number of rows per table.</summary>
public sealed class SqlServerSchemaSnapshot
{
    private static readonly Regex DropConstraint = new(
        @"^ALTER TABLE (?<table>\S.*) DROP CONSTRAINT (?<name>\[(?:[^\]]|\]\])+\]);$", RegexOptions.Compiled );

    // What a constraint is, by its type in sys.objects. A table has one primary key. The snapshot
    // and the squash evaluate the same expression, so it only has to be the same for both.
    private static readonly IReadOnlyDictionary<string, string> Signatures = new Dictionary<string, string>
    {
        ["PK"] = "N''",
        ["D"] = "(SELECT COL_NAME(d.parent_object_id, d.parent_column_id) FROM sys.default_constraints AS d WHERE d.object_id = o.object_id)",
        ["C"] = "(SELECT c.definition FROM sys.check_constraints AS c WHERE c.object_id = o.object_id)",
        ["UQ"] =
            "(SELECT QUOTENAME(COL_NAME(i.object_id, i.column_id)) FROM sys.key_constraints AS k " +
            "JOIN sys.index_columns AS i ON i.object_id = k.parent_object_id AND i.index_id = k.unique_index_id " +
            "WHERE k.object_id = o.object_id ORDER BY i.key_ordinal FOR XML PATH(''))",
        ["F"] =
            "(SELECT QUOTENAME(COL_NAME(f.parent_object_id, f.parent_column_id)) + QUOTENAME(OBJECT_SCHEMA_NAME(f.referenced_object_id)) " +
            "+ QUOTENAME(OBJECT_NAME(f.referenced_object_id)) + QUOTENAME(COL_NAME(f.referenced_object_id, f.referenced_column_id)) " +
            "FROM sys.foreign_key_columns AS f WHERE f.constraint_object_id = o.object_id ORDER BY f.constraint_column_id FOR XML PATH(''))"
    };

    private readonly byte[] _package;

    // The constraints that SQL Server named, and their signatures. The names differ in every database.
    private readonly IReadOnlyDictionary<string, (string Type, string Signature)> _generatedNames;

    public IReadOnlyDictionary<string, long> RowCounts { get; }

    /// <summary>The columns of each table.</summary>
    public ILookup<string, string> Columns { get; }

    private SqlServerSchemaSnapshot( byte[] package, IReadOnlyDictionary<string, (string Type, string Signature)> generatedNames, IReadOnlyDictionary<string, long> rowCounts,
        ILookup<string, string> columns )
    {
        _package = package;
        _generatedNames = generatedNames;
        RowCounts = rowCounts;
        Columns = columns;
    }

    public static async Task<SqlServerSchemaSnapshot> ReadAsync( string connectionString, CancellationToken cancellationToken )
    {
        var generatedNames = new Dictionary<string, (string Type, string Signature)>( StringComparer.Ordinal );
        var rowCounts = new SortedDictionary<string, long>( StringComparer.Ordinal );
        var columns = new List<(string Table, string Column)>();

        await using ( var connection = new SqlConnection( connectionString ) )
        {
            await connection.OpenAsync( cancellationToken ).ConfigureAwait( false );

            var signature = string.Join( " ", Signatures.Select( entry => $"WHEN '{entry.Key}' THEN {entry.Value}" ) );

            await using ( var command = new SqlCommand(
                $"""
                SELECT QUOTENAME(o.name), RTRIM(o.type), CASE o.type {signature} END
                FROM sys.objects AS o
                WHERE o.object_id IN (
                    SELECT object_id FROM sys.default_constraints WHERE is_system_named = 1 UNION ALL
                    SELECT object_id FROM sys.check_constraints WHERE is_system_named = 1 UNION ALL
                    SELECT object_id FROM sys.key_constraints WHERE is_system_named = 1 UNION ALL
                    SELECT object_id FROM sys.foreign_keys WHERE is_system_named = 1)
                """, connection ) )
            await using ( var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                    generatedNames[reader.GetString( 0 )] = (reader.GetString( 1 ), reader.GetString( 2 ));
            }

            await using ( var command = new SqlCommand(
                """
                SELECT SCHEMA_NAME(t.schema_id) + '.' + t.name, SUM(p.rows)
                FROM sys.tables AS t JOIN sys.partitions AS p ON p.object_id = t.object_id AND p.index_id IN (0, 1)
                GROUP BY t.schema_id, t.name
                """, connection ) )
            await using ( var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                    rowCounts[reader.GetString( 0 )] = reader.GetInt64( 1 );
            }

            await using ( var command = new SqlCommand(
                "SELECT SCHEMA_NAME(t.schema_id) + '.' + t.name, c.name FROM sys.tables AS t JOIN sys.columns AS c ON c.object_id = t.object_id", connection ) )
            await using ( var reader = await command.ExecuteReaderAsync( cancellationToken ).ConfigureAwait( false ) )
            {
                while ( await reader.ReadAsync( cancellationToken ).ConfigureAwait( false ) )
                    columns.Add( (reader.GetString( 0 ), reader.GetString( 1 )) );
            }
        }

        // The squash is verified by running it, so DacFx need not resolve every reference, such
        // as one to a table in another database.
        var options = new DacExtractOptions
        {
            VerifyExtraction = false,
            IgnorePermissions = false,
            IgnoreUserLoginMappings = false,
            ExtractApplicationScopedObjectsOnly = false
        };

        using var package = new MemoryStream();
        var database = new SqlConnectionStringBuilder( connectionString ).InitialCatalog;

        await Task.Run(
            () => new DacServices( connectionString ).Extract( package, database, "squash", new Version( 1, 0 ), null, null, options, cancellationToken ),
            cancellationToken ).ConfigureAwait( false );

        return new SqlServerSchemaSnapshot( package.ToArray(), generatedNames, rowCounts, columns.ToLookup( column => column.Table, column => column.Column ) );
    }

    /// <summary>The script that turns one schema into the other, as DacFx writes it for sqlcmd.</summary>
    public static string Difference( SqlServerSchemaSnapshot before, SqlServerSchemaSnapshot after )
    {
        using var source = DacPackage.Load( new MemoryStream( after._package ) );
        using var target = DacPackage.Load( new MemoryStream( before._package ) );

        return DacServices.GenerateDeployScript( source, target, "squash", new DacDeployOptions
        {
            // The range dropped it, so the squash does too.
            BlockOnPossibleDataLoss = false,
            DropObjectsNotInSource = true,
            DropPermissionsNotInSource = true,
            DropRoleMembersNotInSource = true,

            // Differences that DacFx leaves out unless told otherwise.
            IgnorePermissions = false,
            IgnoreRoleMembership = false,
            IgnoreUserSettingsObjects = false,
            IgnoreFillFactor = false,
            IgnoreIndexPadding = false,
            IgnoreFilegroupPlacement = false,

            // The scratch databases differ in these.
            ScriptDatabaseOptions = false,
            IgnoreLoginSids = true,
            ExcludeObjectTypes = [ObjectType.Files],

            DisableAndReenableDdlTriggers = false
        } );
    }

    /// <summary>Finds each constraint that SQL Server named by what it is, not by its name in the scratch database.</summary>
    public string LookUpGeneratedNames( string script )
    {
        var batches = SqlServerSnapshotCanonicalizer.Batches( script ).Select( batch =>
        {
            var match = DropConstraint.Match( batch );

            if ( match.Success && _generatedNames.TryGetValue( match.Groups["name"].Value, out var constraint ) )
            {
                var table = Quote( match.Groups["table"].Value );

                return
                    $"""
                    DECLARE @drop nvarchar(max) = (
                        SELECT TOP (1) N'ALTER TABLE {table} DROP CONSTRAINT ' + QUOTENAME(o.name)
                        FROM sys.objects AS o
                        WHERE o.parent_object_id = OBJECT_ID(N'{table}') AND o.type = '{constraint.Type}'
                        AND {Signatures[constraint.Type]} = N'{Quote( constraint.Signature )}');
                    IF @drop IS NULL THROW 50000, N'A constraint to drop was not found on {table}.', 1;
                    EXEC (@drop);
                    """.ReplaceLineEndings( "\n" );
            }

            if ( _generatedNames.Keys.FirstOrDefault( name => batch.Contains( name, StringComparison.Ordinal ) ) is { } generated )
                throw new MigrationException(
                    $"The range changes the constraint {generated}. SQL Server generated that name, so it differs in every database. " +
                    "Give the constraint a name in the migration that creates it, or start the range at that migration." );

            return batch;
        } );

        return SqlServerSnapshotCanonicalizer.Join( batches );
    }

    private static string Quote( string text ) => text.Replace( "'", "''" );
}
