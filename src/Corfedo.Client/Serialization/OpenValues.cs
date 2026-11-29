using System.Collections.Frozen;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using Corfedo.Client.Models;

namespace Corfedo.Client.Serialization;

// The wire labels of an enum, as the JSON context writes them.
internal static class EnumLabels<T> where T : struct, Enum
{
    private static readonly FrozenDictionary<T, string> Labels = Enum.GetValues<T>().ToFrozenDictionary(value => value, value =>
        JsonSerializer.Deserialize(JsonSerializer.SerializeToUtf8Bytes(value, (JsonTypeInfo<T>)CorfedoJson.Context.GetTypeInfo(typeof(T))!),
            CorfedoJson.Context.String)!);
    private static readonly FrozenDictionary<string, T> Values = Labels.ToFrozenDictionary(x => x.Value, x => x.Key, StringComparer.Ordinal);

    internal static string Label(T value) => Labels.TryGetValue(value, out var label) ? label : throw new ArgumentOutOfRangeException(nameof(value));
    internal static T? Value(string label) => Values.TryGetValue(label, out var value) ? value : null;
}

/// <summary>
/// Reads and writes a response enum value as its wire label, known or not. The generated models name it on each <see cref="Open{T}"/> property,
/// so any JSON context that includes them uses it.
/// </summary>
public sealed class OpenConverter<T> : JsonConverter<Open<T>> where T : struct, Enum
{
    public override Open<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 } label ? new(label) : throw new JsonException("An enum label is required.");

    public override void Write(Utf8JsonWriter writer, Open<T> value, JsonSerializerOptions options) => writer.WriteStringValue(value.Label);
}

/// <summary>Reads and writes a list of response enum values as their wire labels; see <see cref="OpenConverter{T}"/>.</summary>
public sealed class OpenListConverter<T> : JsonConverter<IReadOnlyList<Open<T>>> where T : struct, Enum
{
    private static readonly OpenConverter<T> Item = new();

    public override IReadOnlyList<Open<T>> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartArray) throw new JsonException("An array of enum labels is required.");
        var values = new List<Open<T>>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray) values.Add(Item.Read(ref reader, typeof(Open<T>), options));
        return values;
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<Open<T>> value, JsonSerializerOptions options)
    {
        writer.WriteStartArray();
        foreach (var item in value) Item.Write(writer, item, options);
        writer.WriteEndArray();
    }
}

// The generated union converters: a variant is chosen by its discriminator, wherever it stands in the object.
internal static class UnionJson
{
    internal static string Kind(Utf8JsonReader reader, string discriminator)
    {
        if (reader.TokenType != JsonTokenType.StartObject) throw new JsonException("A union value must be a JSON object.");
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var found = reader.ValueTextEquals(discriminator);
            reader.Read();
            if (found)
                return reader.TokenType == JsonTokenType.String && reader.GetString() is { Length: > 0 } kind ? kind
                    : throw new JsonException($"A union value's {discriminator} must be a string.");
            reader.Skip();
        }
        throw new JsonException($"A union value requires its {discriminator}.");
    }

    // A variant uses the SDK's own metadata, so a consumer's JSON context that includes a union needs no entries for its variants. Request
    // reads keep the request context, which rejects unknown members.
    internal static T Read<T>(ref Utf8JsonReader reader, JsonSerializerOptions options) =>
        JsonSerializer.Deserialize(ref reader, CorfedoJson.Metadata<T>(options)) ?? throw new JsonException("A union value cannot be null.");

    internal static void Write<T>(Utf8JsonWriter writer, T value, JsonSerializerOptions options) =>
        JsonSerializer.Serialize(writer, value, CorfedoJson.Metadata<T>(options));
}
