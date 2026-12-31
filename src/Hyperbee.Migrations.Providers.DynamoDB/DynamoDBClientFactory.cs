using System.Data.Common;
using Amazon;
using Amazon.DynamoDBv2;
using Amazon.Runtime;
using Amazon.Runtime.CredentialManagement;

namespace Hyperbee.Migrations.Providers.DynamoDB;

/// <summary>
/// Creates a client from a connection string, for tools that take one: the standalone runner
/// and the squash CLI. An application can register any <see cref="IAmazonDynamoDB"/>.
/// </summary>
/// <remarks>
/// The keys are <c>Region</c>, <c>ServiceUrl</c>, <c>Profile</c>, <c>AccessKey</c> and
/// <c>SecretKey</c>, all optional. Whatever is left out comes from the usual AWS places, such
/// as environment variables or the role of the machine.
/// </remarks>
public static class DynamoDBClientFactory
{
    private static readonly string[] Keys = ["Region", "ServiceUrl", "Profile", "AccessKey", "SecretKey"];

    public static AmazonDynamoDBClient Create( string connectionString )
    {
        var values = new DbConnectionStringBuilder { ConnectionString = connectionString ?? "" };

        foreach ( string key in values.Keys )
        {
            if ( !Keys.Contains( key, StringComparer.OrdinalIgnoreCase ) )
                throw new ArgumentException( $"Unknown key `{key}` in the DynamoDB connection string. Use {string.Join( ", ", Keys )}.", nameof( connectionString ) );
        }

        var config = new AmazonDynamoDBConfig();
        var region = Value( "Region" );

        if ( Value( "ServiceUrl" ) is { } serviceUrl )
        {
            config.ServiceURL = serviceUrl;
            config.AuthenticationRegion = region ?? "us-east-1";
        }
        else if ( region != null )
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName( region );
        }

        return Credentials() is { } credentials
            ? new AmazonDynamoDBClient( credentials, config )
            : new AmazonDynamoDBClient( config );

        AWSCredentials Credentials()
        {
            if ( Value( "AccessKey" ) is { } accessKey )
                return new BasicAWSCredentials( accessKey, Value( "SecretKey" ) );

            if ( Value( "Profile" ) is not { } profile )
                return null;

            return new CredentialProfileStoreChain().TryGetAWSCredentials( profile, out var found )
                ? found
                : throw new ArgumentException( $"The AWS profile `{profile}` was not found.", nameof( connectionString ) );
        }

        string Value( string key ) =>
            values.TryGetValue( key, out var value ) && value is string { Length: > 0 } text ? text : null;
    }
}
