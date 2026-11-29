using System.Text.Json;
using System.Text.Json.Serialization;
using Corfedo.Client.Models;

namespace Corfedo.Extensions.AI;

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    RespectNullableAnnotations = true,
    Converters = [typeof(StrictEnum<ScopeNameTarget>),
        typeof(StrictEnum<SymbolNameMatch>), typeof(StrictEnum<CodeDeclarationKind>), typeof(StrictEnum<CodeCompletionField>)])]
[JsonSerializable(typeof(RepositoryResult))]
[JsonSerializable(typeof(ScopeResult))]
[JsonSerializable(typeof(SearchResult))]
[JsonSerializable(typeof(SymbolLookupResult))]
[JsonSerializable(typeof(FileResult))]
[JsonSerializable(typeof(TreeResult))]
[JsonSerializable(typeof(SymbolsResult))]
[JsonSerializable(typeof(ChunksResult))]
[JsonSerializable(typeof(CompletionResult))]
[JsonSerializable(typeof(ConnectionResult))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(int))]
[JsonSerializable(typeof(uint))]
[JsonSerializable(typeof(ulong))]
[JsonSerializable(typeof(long))]
[JsonSerializable(typeof(bool))]
[JsonSerializable(typeof(Guid))]
[JsonSerializable(typeof(long?))]
[JsonSerializable(typeof(ScopeNameTarget))]
[JsonSerializable(typeof(SymbolNameMatch))]
[JsonSerializable(typeof(CodeDeclarationKind?))]
[JsonSerializable(typeof(CodeCompletionField))]
[JsonSerializable(typeof(ulong?))]
[JsonSerializable(typeof(uint?))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(ulong[][]))]
[JsonSerializable(typeof(object))]
[JsonSerializable(typeof(Dictionary<string, object?>))]
internal partial class ToolJson : JsonSerializerContext;

// Enum arguments use their wire names and reject integers, so schemas list the accepted values.
internal sealed class StrictEnum<T>() : JsonStringEnumConverter<T>(null, false) where T : struct, Enum;
