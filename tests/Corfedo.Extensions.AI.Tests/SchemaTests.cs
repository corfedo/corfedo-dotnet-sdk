using System.Text.Json;
using Corfedo.Client.Tests;
using Xunit;

namespace Corfedo.Extensions.AI.Tests;

public class SchemaTests
{
    [Fact]
    public async Task CreationIsLocalAndSelectionsAreIsolated()
    {
        using var client = await ToolsFixture.Open((_, _) => throw new Exception("Unexpected network call."));
        var defaults = client.GetAITools();
        Assert.Equal(9, defaults.Count);
        Assert.DoesNotContain(defaults, t => t.Name is "connection_info" or "read_context");
        Assert.Single(client.GetAITools(new() { Groups = CorfedoAIToolGroups.None, Tools = ["search_code", "search_code"] }));
        Assert.Equal(10, client.GetAITools(new() { Groups = CorfedoAIToolGroups.Default | CorfedoAIToolGroups.Diagnostics }).Count);
        Assert.Throws<ArgumentException>(() => client.GetAITools(new() { Tools = ["unknown"] }));
        // The masked-credential sentence is the consumer's to add to its prompt, once; no tool description repeats it.
        Assert.Contains("credential the index hides", CorfedoAITools.Instructions, StringComparison.Ordinal);
        Assert.DoesNotContain(client.GetAITools(new() { Groups = CorfedoAIToolGroups.Default | CorfedoAIToolGroups.Diagnostics }),
            t => t.Description.Contains("credential the index hides", StringComparison.Ordinal));
        foreach (var tool in defaults)
        {
            var schema = tool.JsonSchema;
            Assert.Equal("object", schema.GetProperty("type").GetString());
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            Assert.DoesNotContain(schema.GetProperty("properties").EnumerateObject(), p => p.Name is "scope" or "options" or "request" or "tenant" or "deadlineMilliseconds");
            Assert.NotNull(tool.ReturnJsonSchema);
        }
        var search = defaults.Single(t => t.Name == "search_code");
        Assert.Contains(search.JsonSchema.GetProperty("required").EnumerateArray(), p => p.GetString() == "query");
        Assert.Equal(["query", "limit", "next"], search.JsonSchema.GetProperty("properties").EnumerateObject().Select(p => p.Name));
        // Enum arguments list their accepted values, as MCP tools/list does.
        string[] Values(string tool, string argument) => [.. defaults.Single(t => t.Name == tool).JsonSchema.GetProperty("properties").GetProperty(argument)
            .GetProperty("enum").EnumerateArray().Where(v => v.ValueKind == System.Text.Json.JsonValueKind.String).Select(v => v.GetString()!)];
        Assert.Equal(["repositories", "contexts", "all", "owners"], Values("lookup_scope", "target"));
        Assert.Equal(["exact", "contains", "regex"], Values("lookup_symbols", "match"));
        Assert.Equal(15, Values("lookup_symbols", "kind").Length);
        Assert.DoesNotContain("impl", Values("lookup_symbols", "kind"));
        Assert.Equal(["filename", "path", "symbol"], Values("complete_code", "field"));
        // The query interpretation is internal to the platform; no description teaches interpretation fields.
        Assert.DoesNotContain("ident:", search.Description + search.JsonSchema.GetRawText(), StringComparison.Ordinal);
    }

    // The platform MCP tools/list arguments: name:type, ! when required, =default, [accepted values]. read_chunks exists only here.
    private static readonly Dictionary<string, string> McpArguments = new()
    {
        ["complete_code"] = "field:string![filename|path|symbol] prefix:string! caseSensitive:boolean=true repos:array limit:integer=20",
        ["connection_info"] = "",
        ["list_file_symbols"] = "repo:string! path:string! limit:integer=100 next:string",
        ["list_repositories"] = "limit:integer=25 next:string",
        ["list_tree"] = "repo:string! dir:string=\"\" limit:integer=100 next:string",
        ["lookup_scope"] = "prefix:string! target:string=\"all\"[repositories|contexts|all|owners] limit:integer=20",
        ["lookup_symbols"] = "name:string! match:string=\"exact\"[exact|contains|regex] kind:string[function|method|class|interface|struct|enum|variable|constant|type|module|trait|macro|resource|constructor|property] caseSensitive:boolean=true repos:array limit:integer=20",
        ["read_file"] = "repo:string! path:string! startLine:integer endLine:integer maxBytes:integer=32768",
        ["search_code"] = "query:string! limit:integer=20 next:string",
        ["read_chunks"] = "repo:string! path:string! spans:array contextLines:integer=2",
    };

    [Fact]
    public async Task ArgumentsMatchTheMcpTools()
    {
        using var client = await ToolsFixture.Open((_, _) => throw new Exception("Unexpected network call."));
        var tools = client.GetAITools(new() { Groups = CorfedoAIToolGroups.Default | CorfedoAIToolGroups.Diagnostics });
        Assert.Equal(McpArguments.Keys.Order(), tools.Select(t => t.Name).Order());
        foreach (var tool in tools) Assert.Equal((tool.Name, McpArguments[tool.Name]), (tool.Name, Arguments(tool.JsonSchema)));
    }

    private static string Arguments(JsonElement schema)
    {
        var required = schema.TryGetProperty("required", out var names) ? names.EnumerateArray().Select(n => n.GetString()).ToHashSet() : [];
        return string.Join(' ', schema.GetProperty("properties").EnumerateObject().Select(property =>
        {
            var value = property.Value;
            var type = value.GetProperty("type") is { ValueKind: JsonValueKind.Array } types
                ? types.EnumerateArray().Select(t => t.GetString()).First(t => t != "null") : value.GetProperty("type").GetString();
            var text = $"{property.Name}:{type}{(required.Contains(property.Name) ? "!" : "")}";
            if (value.TryGetProperty("default", out var fallback) && fallback.ValueKind != JsonValueKind.Null) text += "=" + fallback.GetRawText();
            if (value.TryGetProperty("enum", out var values))
                text += "[" + string.Join('|', values.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString())) + "]";
            return text;
        }));
    }

    // Arguments and results address code by repository name, path, directory and revision only.
    [Fact]
    public async Task SchemasCarryNoInternalIdentity()
    {
        using var client = await ToolsFixture.Open((_, _) => throw new Exception("Unexpected network call."));
        string[] forbidden = ["build", "buildId", "attempt", "part", "partition", "file", "fileOrdinal", "symbolOrdinal", "snapshot", "snapshotRevision", "evidence", "repositoryId"];
        foreach (var tool in client.GetAITools(new() { Groups = CorfedoAIToolGroups.Default | CorfedoAIToolGroups.Diagnostics }))
        {
            var names = new HashSet<string>();
            Collect(tool.JsonSchema, names);
            Collect(tool.ReturnJsonSchema!.Value, names);
            Assert.Empty(names.Intersect(forbidden));
        }

        static void Collect(JsonElement schema, HashSet<string> names)
        {
            if (schema.ValueKind == JsonValueKind.Array) foreach (var item in schema.EnumerateArray()) Collect(item, names);
            if (schema.ValueKind != JsonValueKind.Object) return;
            foreach (var member in schema.EnumerateObject())
            {
                if (member.Name == "properties") foreach (var property in member.Value.EnumerateObject()) names.Add(property.Name);
                Collect(member.Value, names);
            }
        }
    }

    [Theory]
    [InlineData("{\"query\":\"x\",\"limit\":51}")]
    [InlineData("{\"query\":\"x\",\"limit\":0}")]
    [InlineData("{\"query\":\"x\",\"tenant\":\"secret\"}")]
    [InlineData("{\"query\":null}")]
    [InlineData("{\"limit\":5}")]
    [InlineData("{\"query\":\"x\",\"limit\":\"20\"}")]
    [InlineData("{\"query\":\"x\",\"regex\":true}")]
    [InlineData("{\"query\":\"x\",\"resultType\":\"repository\"}")]
    [InlineData("{\"prefix\":\"x\",\"target\":1}", "lookup_scope")]
    [InlineData("{\"prefix\":\"x\",\"target\":\"repos\"}", "lookup_scope")]
    [InlineData("{\"name\":\"x\",\"match\":\"prefix\"}", "lookup_symbols")]
    public async Task InvalidArgumentsDoNotCallSdk(string args, string tool = "search_code")
    {
        using var client = await ToolsFixture.Open((_, _) => throw new Exception("Unexpected network call."));
        var error = await Assert.ThrowsAsync<CorfedoAIToolException>(() => ToolsFixture.Invoke(ToolsFixture.Tool(client, tool), args));
        Assert.Equal("InvalidArguments", error.Code);
        Assert.Null(error.InnerException);
    }
}
