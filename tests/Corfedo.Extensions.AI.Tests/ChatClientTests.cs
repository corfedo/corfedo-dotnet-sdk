using System.ComponentModel;
using System.Text.Json;
using Corfedo.Client;
using Corfedo.Client.Models;
using Corfedo.Client.Tests;
using Microsoft.Extensions.AI;
using Xunit;

namespace Corfedo.Extensions.AI.Tests;

public class ChatClientTests
{
    private static readonly Guid Run = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001");
    private static readonly Guid Conversation = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002");
    private static readonly Guid Profile = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000004");
    private static readonly Guid Call = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000005");
    private static readonly Guid CoreCall = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000006");

    private static readonly string Started = Event("run.started",
        $$"""{"type":"run.started","runId":"{{Run}}","conversationId":"{{Conversation}}","messageId":"{{Guid.NewGuid()}}","profileId":"{{Profile}}"}""");
    private static readonly string CoreTool = Event("tool.started",
        $$"""{"type":"tool.started","sequence":"2","callId":"{{CoreCall}}","name":"search_code","arguments":"{\"query\":\"shards\"}","subagent":false}""");
    private static readonly string Requires = Event("run.requires_action",
        $$"""{"type":"run.requires_action","sequence":"5","calls":[{"callId":"{{Call}}","name":"read_local","arguments":{"path":"notes.txt"},"deadline":"2026-10-27T12:00:00Z"}]}""");
    private static readonly string Outcomes = Event("tool_results.outcomes",
        $$"""{"type":"tool_results.outcomes","runId":"{{Run}}","outcomes":[{"callId":"{{Call}}","outcome":"accepted"}]}""");
    private const string Usage = """{"inputTokens":"30","outputTokens":"12","cachedInputTokens":"4","modelCalls":2,"cost":{"amount":0.1,"currency":"USD","reported":0.1,"estimated":0}}""";

    private static string Event(string type, string data) => $"event: {type}\ndata: {data}\n\n";
    private static string Delta(ulong sequence, int step, string text) =>
        Event("text.delta", $$"""{"type":"text.delta","sequence":"{{sequence}}","step":{{step}},"text":"{{text}}"}""");
    private static string Step(ulong sequence, int step, string finish) =>
        Event("step.completed", $$"""{"type":"step.completed","sequence":"{{sequence}}","step":{{step}},"finish":"{{finish}}"}""");
    private static string Snapshot(ulong sequence, string steps) => Event("run.snapshot",
        $$"""{"type":"run.snapshot","runId":"{{Run}}","sequence":"{{sequence}}","status":"running","steps":{{steps}},"pendingCalls":[]}""");
    private static string Completed(ulong sequence, string answer, string outcome = "completed") => Event("run.completed",
        $$"""{"type":"run.completed","sequence":"{{sequence}}","outcome":"{{outcome}}","answer":{{answer}},"citations":{},"usage":""" + Usage + "}");

    private sealed record Request(string Path, JsonElement Body);

    private static (CorfedoClient Client, List<Request> Requests) Client(params Func<HttpResponseMessage>[] responses)
    {
        var requests = new List<Request>();
        var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), new ScriptedHandler(async (request, ct) =>
        {
            var body = request.Content is null ? "null" : await request.Content.ReadAsStringAsync(ct);
            requests.Add(new(request.RequestUri!.PathAndQuery, JsonDocument.Parse(body).RootElement.Clone()));
            return responses[requests.Count - 1]();
        }));
        client.Ai.RetryDelay = _ => TimeSpan.Zero;
        return (client, requests);
    }

    [Description("Reads a local file.")]
    private static string ReadLocal([Description("The file.")] string path) => $"contents of {path}";

    [Fact]
    public async Task Function_invocation_runs_client_tools_and_continues_the_conversation_by_call_IDs()
    {
        var (client, requests) = Client(
            () => Fixtures.Events(Started + Delta(1, 1, "Let me read") + CoreTool + Step(3, 1, "toolCalls") + Requires),
            () => Fixtures.Events(Outcomes + Snapshot(6, """[{"step":1,"text":"Let me read","committed":true}]""") + Delta(7, 2, "It says hi") + Completed(9, "\"It says hi\"")));
        using (client)
        using (var chat = new CorfedoChatClient(client).AsBuilder().UseFunctionInvocation().Build())
        {
            var response = await chat.GetResponseAsync("What do my notes say?", new() { Tools = [AIFunctionFactory.Create(ReadLocal, "read_local")] });

            Assert.Equal("It says hi", response.Messages.Last().Text);
            Assert.Equal((Conversation.ToString("D"), Run.ToString("D")), (response.ConversationId, response.ResponseId));
            Assert.Equal((30L, 12L, 4L), (response.Usage!.InputTokenCount!.Value, response.Usage.OutputTokenCount!.Value, response.Usage.CachedInputTokenCount!.Value));
            var informational = response.Messages.SelectMany(x => x.Contents).OfType<FunctionCallContent>().Single(x => x.CallId == CoreCall.ToString("D"));
            Assert.True(informational.InformationalOnly);
            Assert.Equal(("search_code", "shards"), (informational.Name, ((JsonElement)informational.Arguments!["query"]!).GetString()));

            Assert.Equal(["/api/v1/ai/messages", $"/api/v1/ai/conversations/{Conversation}/tool-results"], requests.Select(x => x.Path));
            var tool = requests[0].Body.GetProperty("clientTools")[0];
            Assert.Equal(("read_local", "Reads a local file."), (tool.GetProperty("name").GetString(), tool.GetProperty("description").GetString()));
            Assert.Equal("string", tool.GetProperty("parameters").GetProperty("properties").GetProperty("path").GetProperty("type").GetString());
            Assert.False(requests[0].Body.TryGetProperty("conversationId", out _));
            var result = Assert.Single(requests[1].Body.GetProperty("results").EnumerateArray());
            Assert.Equal((Call, "contents of notes.txt"), (result.GetProperty("callId").GetGuid(), result.GetProperty("output").GetString()));
        }
    }

    [Fact]
    public async Task Streaming_yields_each_step_once_across_the_tool_turn_and_ends_with_usage()
    {
        var (client, requests) = Client(
            () => Fixtures.Events(Started + Delta(1, 1, "Let me read") + CoreTool + Step(3, 1, "toolCalls") + Requires),
            () => Fixtures.Events(Outcomes + Snapshot(6, """[{"step":1,"text":"Let me read","committed":true},{"step":2,"text":"It ","committed":false}]""")
                + Delta(7, 2, "says hi"), drop: true),
            () => Fixtures.Events(Completed(9, "\"It says hi\"")));
        using (client)
        using (var chat = new CorfedoChatClient(client).AsBuilder().UseFunctionInvocation().Build())
        {
            List<ChatResponseUpdate> updates = [];
            await foreach (var update in chat.GetStreamingResponseAsync("What do my notes say?", new() { Tools = [AIFunctionFactory.Create(ReadLocal, "read_local")] }))
                updates.Add(update);

            Assert.Equal(["Let me read", "It ", "says hi"], updates.Where(x => x.Text.Length > 0).Select(x => x.Text));
            Assert.Equal([$"{Run:D}:1", $"{Run:D}:2", $"{Run:D}:2"], updates.Where(x => x.Text.Length > 0).Select(x => x.MessageId));
            var last = updates[^1];
            Assert.Equal(ChatFinishReason.Stop, last.FinishReason);
            Assert.Equal(42L, Assert.IsType<UsageContent>(Assert.Single(last.Contents)).Details.TotalTokenCount);
            Assert.Equal("It says hi", Assert.IsType<Corfedo.Client.Ai.AiRunStream>(last.RawRepresentation).Answer!.Value.GetString());
            Assert.Equal($"/api/v1/ai/runs/{Run}/events?after=7", requests[2].Path);
        }
    }

    [Fact]
    public async Task Streaming_fails_only_when_yielded_text_is_discarded()
    {
        var discard = Event("text.discarded", """{"type":"text.discarded","sequence":"4","step":2}""");
        var (client, _) = Client(
            () => Fixtures.Events(Started + Delta(1, 1, "kept") + Step(2, 1, "toolCalls") + Delta(3, 2, "draft") + discard + Completed(5, "\"kept\"")),
            () => Fixtures.Events(Started + Delta(1, 1, "kept") + Step(2, 1, "stop") + Event("text.discarded", """{"type":"text.discarded","sequence":"3","step":2}""") + Completed(5, "\"kept\"")),
            () => Fixtures.Events(Started + Delta(1, 1, "first"), drop: true),
            () => Fixtures.Events(Snapshot(9, """[{"step":1,"text":"other","committed":true}]""")));
        using (client)
        {
            var chat = new CorfedoChatClient(client);
            var error = await Assert.ThrowsAsync<CorfedoOutputDiscardedException>(() => Read(chat));
            Assert.Equal((Run, Conversation), (error.RunId, error.ConversationId));
            Assert.Equal("kept", string.Concat((await Read(chat)).Select(x => x.Text)));
            await Assert.ThrowsAsync<CorfedoOutputDiscardedException>(() => Read(chat));
        }
    }

    [Fact]
    public async Task Structured_answers_are_yielded_once_after_completion_and_invalid_ones_fail()
    {
        var schema = JsonDocument.Parse("""{"type":"object","properties":{"count":{"type":"integer"}},"required":["count"]}""").RootElement;
        var (client, requests) = Client(
            () => Fixtures.Events(Started + Delta(1, 1, "{\\\"count\\\":") + Completed(3, """{"count":2}""")),
            () => Fixtures.Events(Started + Completed(3, "null", "structuredOutputInvalid")));
        using (client)
        {
            var chat = new CorfedoChatClient(client);
            var options = new ChatOptions { ResponseFormat = ChatResponseFormat.ForJsonSchema(schema) };
            var updates = await Read(chat, options);
            Assert.Equal("""{"count":2}""", Assert.Single(updates, x => x.Text.Length > 0).Text);
            Assert.Equal("count", requests[0].Body.GetProperty("outputSchema").GetProperty("required")[0].GetString());

            var failure = await Assert.ThrowsAsync<CorfedoRunException>(() => chat.GetResponseAsync("Count", options));
            Assert.Equal(Corfedo.Client.Models.AiRunOutcome.StructuredOutputInvalid, failure.Outcome);
        }
    }

    [Fact]
    public async Task An_agent_session_continues_the_server_conversation()
    {
        var (client, requests) = Client(
            () => Fixtures.Events(Started + Delta(1, 1, "One") + Completed(2, "\"One\"")),
            () => Fixtures.Events(Started + Delta(1, 1, "Two") + Completed(2, "\"Two\"")));
        using (client)
        {
            var agent = new Microsoft.Agents.AI.ChatClientAgent(new CorfedoChatClient(client));
            var session = await agent.CreateSessionAsync();
            Assert.Equal("One", (await agent.RunAsync("First", session)).Text);
            Assert.Equal("Two", (await agent.RunAsync("Second", session)).Text);

            Assert.False(requests[0].Body.TryGetProperty("conversationId", out _));
            Assert.Equal((Conversation, "Second"), (requests[1].Body.GetProperty("conversationId").GetGuid(), requests[1].Body.GetProperty("text").GetString()));
        }
    }

    [Fact]
    public async Task Corfedo_options_apply_to_the_message_and_are_not_requested_for_tool_results()
    {
        var (client, requests) = Client(
            () => Fixtures.Events(Started + Requires),
            () => Fixtures.Events(Outcomes + Completed(9, "\"Done\"")));
        var built = 0;
        var options = new ChatOptions
        {
            Tools = [AIFunctionFactory.Create(ReadLocal, "read_local")],
            RawRepresentationFactory = _ =>
            {
                built++;
                return new CorfedoChatOptions
                {
                    Sources = new() { Mode = AiSourceMode.Only, Repositories = [new RepositoryGlobSelector { Pattern = "corfedo/web-*" }] },
                    References = [new() { Kind = AiReferenceKind.File, Repository = "corfedo-search", Path = "src/lib.rs" }],
                    Limits = new() { ModelCallBudget = 4 }, Tools = ["search_code"]
                };
            }
        };
        using (client)
        using (var chat = new CorfedoChatClient(client).AsBuilder().UseFunctionInvocation().Build())
        {
            Assert.Equal("Done", (await chat.GetResponseAsync("What do my notes say?", options)).Text);

            Assert.Equal(1, built);
            var message = requests[0].Body;
            Assert.Equal(("only", "corfedo/web-*"), (message.GetProperty("sources").GetProperty("mode").GetString(),
                message.GetProperty("sources").GetProperty("repositories")[0].GetProperty("pattern").GetString()));
            Assert.Equal("src/lib.rs", message.GetProperty("references")[0].GetProperty("path").GetString());
            Assert.Equal(4, message.GetProperty("limits").GetProperty("modelCallBudget").GetInt32());
            Assert.Equal("search_code", message.GetProperty("tools")[0].GetString());
            Assert.Equal(["results"], requests[1].Body.EnumerateObject().Select(x => x.Name).Where(x => x != "stream"));
        }
    }

    [Fact]
    public async Task Agent_options_carry_corfedo_options_to_each_message()
    {
        var (client, requests) = Client(
            () => Fixtures.Events(Started + Completed(2, "\"One\"")),
            () => Fixtures.Events(Started + Completed(2, "\"Two\"")));
        using (client)
        {
            var agent = new Microsoft.Agents.AI.ChatClientAgent(new CorfedoChatClient(client), new Microsoft.Agents.AI.ChatClientAgentOptions
            {
                ChatOptions = new() { RawRepresentationFactory = _ => new CorfedoChatOptions { Tools = ["search_code"] } }
            });
            var session = await agent.CreateSessionAsync();
            await agent.RunAsync("First", session);
            await agent.RunAsync("Second", session);

            Assert.All(requests, x => Assert.Equal("search_code", x.Body.GetProperty("tools")[0].GetString()));
        }
    }

    [Fact]
    public async Task Input_the_adapter_cannot_send_is_rejected_before_any_request()
    {
        var (client, requests) = Client();
        using (client)
        {
            var chat = new CorfedoChatClient(client);
            ChatMessage user = new(ChatRole.User, "Hi");
            var cases = new (string Input, IEnumerable<ChatMessage> Messages, ChatOptions? Options)[]
            {
                ("system message", [new(ChatRole.System, "Be brief")], null),
                ("messages", [user, new(ChatRole.User, "Again")], null),
                ("ChatOptions.Temperature", [user], new() { Temperature = 0.2f }),
                ("ChatOptions.Instructions", [user], new() { Instructions = "Be brief" }),
                ("ChatOptions.ModelId", [user], new() { ModelId = "gpt-5" }),
                ("ChatOptions.ConversationId", [user], new() { ConversationId = "thread-1" }),
                ("FunctionResultContent", [new(ChatRole.Tool, [new FunctionResultContent(Call.ToString("D"), "x")])], null),
                ("tool web_search", [user], new() { Tools = [new HostedWebSearchTool()] }),
                ("message content", [new(ChatRole.User, [new DataContent(new byte[] { 1 }, "image/png")])], null),
                ("ChatOptions.RawRepresentationFactory", [user], new() { RawRepresentationFactory = _ => new ChatOptions() }),
                ("ChatOptions.AdditionalProperties", [user], new() { AdditionalProperties = new() { ["sources"] = "all" } }),
            };
            foreach (var (input, messages, options) in cases)
            {
                var error = await Assert.ThrowsAsync<CorfedoUnsupportedInputException>(() => chat.GetResponseAsync(messages, options));
                Assert.Equal((input, "unsupported_input"), (error.Input, error.Code));
            }
            Assert.Empty(requests);
        }
    }

    private static async Task<List<ChatResponseUpdate>> Read(IChatClient chat, ChatOptions? options = null)
    {
        List<ChatResponseUpdate> updates = [];
        await foreach (var update in chat.GetStreamingResponseAsync("Question", options)) updates.Add(update);
        return updates;
    }
}
