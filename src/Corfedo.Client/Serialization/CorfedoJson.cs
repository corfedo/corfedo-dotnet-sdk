using System.Text.Json;
using System.Text.Json.Serialization;
using Corfedo.Client.Models;
using System.Text.Json.Serialization.Metadata;

namespace Corfedo.Client.Serialization;

internal static partial class CorfedoJson
{
    internal static CorfedoJsonContext Context { get; } = new(CreateOptions());
    private static CorfedoJsonContext RequestContext { get; } = new(CreateOptions(request: true));

    // The SDK's metadata for a type: the request context's when the options are its own, otherwise the response context's.
    internal static JsonTypeInfo<T> Metadata<T>(JsonSerializerOptions options) =>
        (JsonTypeInfo<T>)(ReferenceEquals(options, RequestContext.Options) ? RequestContext : Context).GetTypeInfo(typeof(T))!;

    private static JsonSerializerOptions CreateOptions(bool request = false)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            RespectNullableAnnotations = true,
            UnmappedMemberHandling = request ? JsonUnmappedMemberHandling.Disallow : JsonUnmappedMemberHandling.Skip,
            AllowDuplicateProperties = false,
            AllowOutOfOrderMetadataProperties = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            MaxDepth = 40
        };
        AddEnums(options);
        return options;
    }

    /// <summary>An enum label in a response header, known or not, as the JSON body would read it; a missing or malformed label is a protocol
    /// mismatch.</summary>
    internal static Open<T> ReadLabel<T>(string? label, string operation) where T : struct, Enum =>
        label is { Length: > 0 } && label.All(char.IsAsciiLetter) ? new(label) : throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation);

    internal static T Read<T>(ReadOnlyMemory<byte> bytes, JsonTypeInfo<T> type, Action<T> validate, bool request = false)
    {
        var metadata = request ? (JsonTypeInfo<T>)RequestContext.GetTypeInfo(typeof(T))! : type;
        var result = JsonSerializer.Deserialize(bytes.Span, metadata) ?? throw new JsonException("A JSON object is required.");
        validate(result);
        return result;
    }
}
