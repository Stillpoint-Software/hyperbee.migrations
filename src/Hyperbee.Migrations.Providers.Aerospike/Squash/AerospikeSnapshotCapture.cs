using Aerospike.Client;

namespace Hyperbee.Migrations.Providers.Aerospike.Squash;

/// <summary>
/// Reads the secondary indexes of a cluster as statements that <c>AerospikeResourceRunner</c> can run.
/// </summary>
/// <remarks>
/// Sets are not in the snapshot. The server has no statement that creates one: a set exists once a
/// record is written to it, and a squash carries no records.
/// </remarks>
public static class AerospikeSnapshotCapture
{
    /// <summary>Starts an entry for something that has no statement. A squash that adds one is refused.</summary>
    internal const string Unsupported = "-- not supported: ";

    private const int SettledReads = 3;

    public static async Task<IReadOnlyList<string>> CaptureAsync(
        IAerospikeClient client,
        CancellationToken cancellationToken = default )
    {
        ArgumentNullException.ThrowIfNull( client );
        cancellationToken.ThrowIfCancellationRequested();

        var node = client.Nodes.FirstOrDefault()
            ?? throw new MigrationException(
                "Aerospike snapshot capture failed: no connected nodes. " +
                "Verify the cluster is available before squashing." );

        // The server answers a create or a drop before it has done it, so read until nothing changes.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource( cancellationToken );
        timeout.CancelAfter( TimeSpan.FromMinutes( 1 ) );

        string[] last = null;
        var same = 0;

        while ( true )
        {
            var statements = Request( node, "namespaces" )
                .Split( ';', StringSplitOptions.RemoveEmptyEntries )
                .SelectMany( ns => IndexStatements( Request( node, $"sindex/{ns}" ) ) )
                .Order( StringComparer.Ordinal )
                .Concat( UdfEntries( Request( node, "udf-list" ) ) )
                .ToArray();

            same = last != null && statements.SequenceEqual( last, StringComparer.Ordinal ) ? same + 1 : 0;
            if ( same == SettledReads )
                return statements;

            last = statements;
            await Task.Delay( TimeSpan.FromMilliseconds( 300 ), timeout.Token ).ConfigureAwait( false );
        }
    }

    /// <summary>
    /// The statements for the answer of <c>sindex/[namespace]</c>, which is
    /// <c>ns=test:indexname=ix:set=users:bin=age:type=numeric:indextype=default:context=null:exp=null:state=RW;...</c>.
    /// </summary>
    internal static IEnumerable<string> IndexStatements( string response )
    {
        foreach ( var index in Entries( response, ':' ) )
        {
            string Value( string key ) => index.TryGetValue( key, out var value ) && value is not ("" or "null" or "NULL") ? value : null;

            var name = $"`{Value( "indexname" )}` ON `{Value( "ns" )}`";
            var type = Value( "type" )?.ToUpperInvariant();

            // CREATE INDEX has no form for an index on every set, on the parts of a list or map, or on an expression
            var plain = Value( "set" ) != null && Value( "bin" ) != null
                && type is "STRING" or "NUMERIC" or "GEO2DSPHERE"
                && Value( "context" ) == null && Value( "exp" ) == null
                && (Value( "indextype" ) ?? "default").Equals( "default", StringComparison.OrdinalIgnoreCase );

            yield return plain
                ? $"CREATE INDEX WAIT {name}.`{Value( "set" )}` (`{Value( "bin" )}`) {type}"
                : $"{Unsupported}index {name} {string.Join( ':', index.Where( x => x.Key != "state" ).Select( x => $"{x.Key}={x.Value}" ) )}";
        }
    }

    /// <summary>The entries for the answer of <c>udf-list</c>: <c>filename=a.lua,hash=...,type=LUA;...</c>.</summary>
    internal static IEnumerable<string> UdfEntries( string response ) => Entries( response, ',' )
        .Select( x => $"{Unsupported}UDF module {x.GetValueOrDefault( "filename" )} {x.GetValueOrDefault( "hash" )}" )
        .Order( StringComparer.Ordinal );

    private static IEnumerable<Dictionary<string, string>> Entries( string response, char separator ) => response
        .Split( ';', StringSplitOptions.RemoveEmptyEntries )
        .Select( entry => entry
            .Split( separator )
            .Select( pair => pair.Split( '=', 2 ) )
            .Where( pair => pair.Length == 2 )
            .GroupBy( pair => pair[0].Trim(), pair => pair[1].Trim(), StringComparer.Ordinal )
            .ToDictionary( x => x.Key, x => x.First(), StringComparer.Ordinal ) );

    private static string Request( Node node, string command )
    {
        var response = Info.Request( new InfoPolicy { timeout = 5000 }, node, command ) ?? "";

        return response.StartsWith( "ERROR", StringComparison.OrdinalIgnoreCase ) || response.StartsWith( "FAIL", StringComparison.OrdinalIgnoreCase )
            ? throw new MigrationException( $"Aerospike snapshot capture: `{command}` answered `{response}`." )
            : response;
    }
}
