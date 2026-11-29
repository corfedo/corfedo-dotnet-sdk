using System.Text.Json;
using Corfedo.Client;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;
using Corfedo.Extensions.AI;
using Microsoft.Extensions.AI;

if (JsonSerializer.IsReflectionEnabledByDefault) throw new Exception("Reflection JSON must be disabled.");
var handler = new ScriptedHandler((request, _) => Task.FromResult(Fixtures.Response(request.RequestUri!.AbsolutePath switch
{
    "/api/v1/connection" => Fixtures.Connection(),
    "/api/v1/search" => CorfedoWire.Serialize(new CodeSearchPage
    {
        Status = CodeSearchStatus.Partial,
        Continuation = "cursor",
        Results = [new CodeFileSearchResult { Repository = Fixtures.Repository, RepositoryId = long.MaxValue, Path = "code.cs", Revision = Fixtures.Revision,
            ContentMatch = new() { Ranges = [new() { Start = 0, End = 1 }], Chunks = [new() { Bytes = new() { Start = 0, End = 1 }, Lines = new() { Start = 4, End = 4 }, Content = "x", Highlights = [new() { Start = 0, End = 1 }] }] } }]
    }),
    "/api/v1/code/file" => CorfedoWire.Serialize(new CodeFileResult
    {
        Repository = Fixtures.Repository,
        Path = Fixtures.Path,
        Revision = Fixtures.Revision,
        Status = CodeReadStatus.Found,
        Content = [65],
        Bytes = new() { Start = 0, End = 1 },
        Lines = new() { Start = 1, End = 1 },
        LineCount = 1,
        FileSizeBytes = 1
    }),
    "/api/v1/code/chunks" => CorfedoWire.Serialize(new CodeChunkResult
    {
        Repository = Fixtures.Repository,
        Path = Fixtures.Path,
        Revision = Fixtures.Revision,
        Status = CodeReadStatus.Found,
        Chunks = [new() { Bytes = new() { Start = 0, End = 1 }, Lines = new() { Start = 1, End = 1 }, Content = "A" }]
    }),
    _ => throw new Exception("Unknown route.")
})));
using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
var tools = client.GetAITools(new() { Groups = CorfedoAIToolGroups.Default | CorfedoAIToolGroups.Diagnostics });
if (tools.Count != 10 || handler.Calls != 0) throw new Exception("Tool discovery performed I/O.");
foreach (var tool in tools)
{
    if (tool.JsonSchema.ValueKind != JsonValueKind.Object || tool.ReturnJsonSchema is null) throw new Exception("Schema unavailable.");
    _ = JsonSerializer.Serialize(tool.JsonSchema, tool.JsonSerializerOptions.GetTypeInfo(typeof(JsonElement)));
}
var search = tools.Single(t => t.Name == "search_code");
var result = (JsonElement)(await search.InvokeAsync(new AIFunctionArguments { ["query"] = "x", ["limit"] = 1 }))!;
var json = JsonSerializer.Serialize(result, search.JsonSerializerOptions.GetTypeInfo(typeof(JsonElement)));
if (!json.Contains("cursor") || !json.Contains(Fixtures.Revision) || !json.Contains("partial")) throw new Exception("Result semantics lost.");
if (result.GetProperty("repos")[0].GetProperty("files")[0].GetProperty("lines")[0][0].GetUInt32() != 4) throw new Exception("Match lines lost.");
AIFunctionArguments Address() => new() { ["repo"] = Fixtures.Repository, ["path"] = Fixtures.Path };
var fileArgs = Address(); fileArgs["startLine"] = 1u; fileArgs["endLine"] = 1u;
var file = (JsonElement)(await tools.Single(t => t.Name == "read_file").InvokeAsync(fileArgs))!;
if (file.GetProperty("text").GetString() != "A" || file.GetProperty("revision").GetString() != Fixtures.Revision) throw new Exception("File invocation failed.");
var chunksArgs = Address(); chunksArgs["spans"] = new ulong[][] { [0, 1] };
var chunks = (JsonElement)(await tools.Single(t => t.Name == "read_chunks").InvokeAsync(chunksArgs))!;
if (chunks.GetProperty("chunks")[0].GetProperty("lines")[0].GetUInt64() != 1) throw new Exception("Chunk invocation failed.");
Console.WriteLine("AI NativeAOT smoke passed: all schemas, upstream binding, invocation and result serialization with reflection JSON disabled.");

var run = Guid.NewGuid();
var conversation = Guid.NewGuid();
var call = Guid.NewGuid();
var turns = 0;
string? message = null;
var ai = new ScriptedHandler(async (request, ct) =>
{
    message ??= await request.Content!.ReadAsStringAsync(ct);
    return Fixtures.Events(++turns == 1
        ? $"event: run.started\ndata: {{\"type\":\"run.started\",\"runId\":\"{run}\",\"conversationId\":\"{conversation}\",\"messageId\":\"{Guid.NewGuid()}\",\"profileId\":\"{Guid.NewGuid()}\"}}\n\n"
            + "event: text.delta\ndata: {\"type\":\"text.delta\",\"sequence\":\"1\",\"step\":1,\"text\":\"Reading\"}\n\n"
            + $"event: run.requires_action\ndata: {{\"type\":\"run.requires_action\",\"sequence\":\"2\",\"calls\":[{{\"callId\":\"{call}\",\"name\":\"read_local\",\"arguments\":{{\"path\":\"a\"}},\"deadline\":\"2026-10-27T12:00:00Z\"}}]}}\n\n"
        : $"event: tool_results.outcomes\ndata: {{\"type\":\"tool_results.outcomes\",\"runId\":\"{run}\",\"outcomes\":[{{\"callId\":\"{call}\",\"outcome\":\"accepted\"}}]}}\n\n"
            + $"event: run.completed\ndata: {{\"type\":\"run.completed\",\"sequence\":\"4\",\"outcome\":\"completed\",\"answer\":\"Done\",\"citations\":{{}},\"usage\":{{\"inputTokens\":\"1\",\"outputTokens\":\"1\",\"cachedInputTokens\":\"0\",\"modelCalls\":1,\"cost\":{{\"amount\":0.5,\"currency\":\"USD\",\"reported\":0.5,\"estimated\":0}}}}}}\n\n");
});
using var aiClient = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), ai);
using var chat = new CorfedoChatClient(aiClient);
var function = AIFunctionFactory.Create((string path) => path, "read_local", "Reads a local file.");
var first = await chat.GetResponseAsync("Read a", new()
{
    Tools = [function],
    RawRepresentationFactory = _ => new CorfedoChatOptions
    {
        Sources = new() { Mode = AiSourceMode.Only, Repositories = [new RepositoryGlobSelector { Pattern = "corfedo/*" }] },
        References = [new() { Kind = AiReferenceKind.File, Repository = "corfedo-search", Path = "a" }], Limits = new() { CostCap = 0.5m }
    }
});
if (!message!.Contains("\"pattern\":\"corfedo/*\"") || !message.Contains("\"kind\":\"file\"") || !message.Contains("\"costCap\":0.5"))
    throw new Exception("Chat options were not sent.");
var requested = first.Messages.SelectMany(x => x.Contents).OfType<FunctionCallContent>().Single();
var answer = await chat.GetResponseAsync([new(ChatRole.Tool, [new FunctionResultContent(requested.CallId, new Dictionary<string, object?> { ["text"] = "hi" })])],
    new() { ConversationId = first.ConversationId });
if (first.FinishReason != ChatFinishReason.ToolCalls || answer.Text != "Done" || answer.Usage!.InputTokenCount != 1) throw new Exception("Chat round trip failed.");
Console.WriteLine("Chat NativeAOT smoke passed: server-sent events, run events and a client tool round trip with reflection JSON disabled.");
