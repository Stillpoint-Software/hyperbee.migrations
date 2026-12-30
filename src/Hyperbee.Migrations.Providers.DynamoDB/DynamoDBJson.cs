using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Amazon.Runtime;

namespace Hyperbee.Migrations.Providers.DynamoDB;

// Reads and writes the SDK's request types in the JSON shape the AWS API documents.
internal static class DynamoDBJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        AllowTrailingCommas = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // A misspelled setting must not be ignored.
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true,
        Converters = { new ConstantConverterFactory() }
    };

    // The SDK models its enumerations as classes that wrap a string.
    private sealed class ConstantConverterFactory : JsonConverterFactory
    {
        public override bool CanConvert( Type type ) => typeof( ConstantClass ).IsAssignableFrom( type );

        public override JsonConverter CreateConverter( Type type, JsonSerializerOptions options ) =>
            (JsonConverter) Activator.CreateInstance( typeof( ConstantConverter<> ).MakeGenericType( type ) );
    }

    private sealed class ConstantConverter<T> : JsonConverter<T>
        where T : ConstantClass
    {
        public override T Read( ref Utf8JsonReader reader, Type type, JsonSerializerOptions options ) =>
            (T) Activator.CreateInstance( typeof( T ), reader.GetString() );

        public override void Write( Utf8JsonWriter writer, T value, JsonSerializerOptions options ) =>
            writer.WriteStringValue( value.Value );
    }
}
