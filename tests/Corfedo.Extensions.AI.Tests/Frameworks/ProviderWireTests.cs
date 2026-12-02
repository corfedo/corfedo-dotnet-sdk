using System.ClientModel;
using System.ClientModel.Primitives;
using System.Net;
using System.Net.Sockets;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Text.Json;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;
using LlmTornado;
using LlmTornado.Chat.Models;
using LlmTornado.Code;
using LlmTornado.Microsoft.Extensions.AI;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Microsoft.SemanticKernel.Connectors.OpenAI;
using OllamaSharp;
using Xunit;

namespace Corfedo.Extensions.AI.Tests.Frameworks;

public sealed class ProviderWireTests
{
    [Theory]
    [InlineData("meai")]
    [InlineData("semantic-kernel")]
    [InlineData("agent-framework")]
    [InlineData("ollama")]
    [InlineData("llmtornado")]
    public async Task Provider_adapters_preserve_two_tool_results_and_exact_ids(string framework)
    {
        var reads = 0;
        using var corfedo = await ToolsFixture.Open((request, _) =>
        {
            Assert.EndsWith("/repositories?limit=1", request.RequestUri!.AbsoluteUri);
            Interlocked.Increment(ref reads);
            return Task.FromResult(Fixtures.Response(CorfedoWire.Serialize(new RepositoryPage
                { Repositories = [new() { RepositoryId = long.MaxValue, Name = "sample" }], NextCursor = long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture) })));
        });
        var tools = corfedo.GetAITools(new() { Groups = CorfedoAIToolGroups.None, Tools = ["list_repositories"] });
        var wire = new ProviderHandler(framework);
        using var http = new HttpClient(wire) { BaseAddress = new("http://model.invalid/") };
        string? answer;
        if (framework == "semantic-kernel")
        {
            var builder = Kernel.CreateBuilder();
            builder.AddOpenAIChatCompletion("test-model", "test-key", httpClient: http);
            var kernel = builder.Build();
            kernel.Plugins.AddFromFunctions("corfedo", tools.Select(f => f.AsKernelFunction()));
            var history = new ChatHistory(); history.AddUserMessage("Find repositories");
            answer = (await kernel.GetRequiredService<IChatCompletionService>().GetChatMessageContentAsync(history,
                new OpenAIPromptExecutionSettings { FunctionChoiceBehavior = FunctionChoiceBehavior.Auto() }, kernel)).Content;
        }
        else if (framework is "agent-framework" or "meai")
        {
            using var model = new OpenAI.Chat.ChatClient("test-model", new ApiKeyCredential("test-key"),
                new OpenAI.OpenAIClientOptions { Transport = new HttpClientPipelineTransport(http) }).AsIChatClient();
            if (framework == "agent-framework")
            {
                var agent = new ChatClientAgent(model, tools: [.. tools]);
                answer = (await agent.RunAsync("Find repositories")).Text;
            }
            else
            {
                using var chat = new ChatClientBuilder(model)
                    .UseFunctionInvocation()
                    .Build();
                answer = (await chat.GetResponseAsync("Find repositories", new() { Tools = [.. tools] })).Text;
            }
        }
        else if (framework == "llmtornado")
        {
            using var server = new WireServer(wire);
            var api = new TornadoApi(server.Address, "test-key", LLmProviders.OpenAi);
            using var chat = new ChatClientBuilder(api.AsChatClient(new ChatModel("test-model", LLmProviders.OpenAi)))
                .UseFunctionInvocation()
                .Build();
            answer = (await chat.GetResponseAsync("Find repositories", new() { Tools = [.. tools] })).Text;
            server.ThrowFailure();
        }
        else
        {
            IChatClient model = new OllamaApiClient(http, "test-model");
            using var chat = new ChatClientBuilder(model).UseFunctionInvocation().Build();
            answer = (await chat.GetResponseAsync("Find repositories", new() { Tools = [.. tools] })).Text;
        }
        Assert.Equal("Found sample Ω.", answer);
        Assert.Equal(2, reads); Assert.Equal(2, wire.Calls);
    }

    private sealed class ProviderHandler(string framework) : HttpMessageHandler
    {
        internal int Calls;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var json = body.RootElement;
            var name = Assert.Single(json.GetProperty("tools").EnumerateArray()).GetProperty("function").GetProperty("name").GetString()!;
            Assert.Equal(framework == "semantic-kernel" ? "corfedo-list_repositories" : "list_repositories", name);
            Assert.True(json.GetProperty("tools")[0].GetProperty("function").GetProperty("parameters").TryGetProperty("properties", out var properties));
            Assert.True(properties.TryGetProperty("limit", out _));
            if (Calls == 2)
            {
                var results = json.GetProperty("messages").EnumerateArray().Where(m => m.GetProperty("role").GetString() == "tool").ToArray();
                Assert.Equal(2, results.Length);
                if (framework != "ollama") Assert.Equal(new[] { "call-1", "call-2" }, results.Select(m => m.GetProperty("tool_call_id").GetString()).Order().ToArray());
                foreach (var result in results)
                {
                    using var data = JsonDocument.Parse(result.GetProperty("content").GetString()!);
                    Assert.Equal(JsonValueKind.Object, data.RootElement.ValueKind);
                    Assert.Contains(long.MaxValue.ToString(), data.RootElement.GetRawText());
                    Assert.Contains("sample", data.RootElement.GetRawText());
                }
            }
            else Assert.Equal(1, Calls);
            object message = Calls == 1
                ? new { role = "assistant", content = "", tool_calls = Enumerable.Range(1, 2).Select(i => new
                    { id = "call-" + i, type = "function", function = new { name, arguments = (object)(framework == "ollama" ? new { limit = 1 } : "{\"limit\":1}") } }).ToArray() }
                : new { role = "assistant", content = "Found sample Ω." };
            var payload = framework == "ollama"
                ? JsonSerializer.Serialize(new { model = "test-model", created_at = "2026-10-04T00:00:00Z", message, done = true, done_reason = "stop" }) + "\n"
                : JsonSerializer.Serialize(new { id = "response-" + Calls, @object = "chat.completion", created = 1, model = "test-model",
                    choices = new[] { new { index = 0, message, finish_reason = Calls == 1 ? "tool_calls" : "stop" } } });
            return new(System.Net.HttpStatusCode.OK) { Content = new StringContent(payload, Encoding.UTF8,
                framework == "ollama" ? "application/x-ndjson" : "application/json") };
        }
    }

    /// <summary>Serves the scripted provider over local HTTP for clients that create their own HttpClient.</summary>
    private sealed class WireServer : IDisposable
    {
        private readonly HttpListener listener = new();
        private readonly HttpMessageInvoker provider;
        private ExceptionDispatchInfo? failure;

        internal WireServer(HttpMessageHandler handler)
        {
            provider = new HttpMessageInvoker(handler, disposeHandler: false);
            var port = FreePort();
            Address = new($"http://127.0.0.1:{port}/");
            listener.Prefixes.Add(Address.AbsoluteUri);
            listener.Start();
            _ = Serve();
        }

        internal Uri Address { get; }

        internal void ThrowFailure() => failure?.Throw();

        public void Dispose()
        {
            listener.Close();
            provider.Dispose();
        }

        private async Task Serve()
        {
            while (listener.IsListening)
            {
                HttpListenerContext context;
                try { context = await listener.GetContextAsync(); }
                catch (Exception) when (!listener.IsListening) { return; }
                try
                {
                    using var body = new StreamReader(context.Request.InputStream);
                    using var request = new HttpRequestMessage(new(context.Request.HttpMethod), context.Request.Url)
                        { Content = new StringContent(await body.ReadToEndAsync(), Encoding.UTF8, "application/json") };
                    using var response = await provider.SendAsync(request, CancellationToken.None);
                    context.Response.StatusCode = (int)response.StatusCode;
                    context.Response.ContentType = response.Content.Headers.ContentType?.ToString();
                    await response.Content.CopyToAsync(context.Response.OutputStream);
                }
                catch (Exception error)
                {
                    failure ??= ExceptionDispatchInfo.Capture(error);
                    context.Response.StatusCode = 500;
                }
                context.Response.Close();
            }
        }

        private static int FreePort()
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            return ((IPEndPoint)socket.LocalEndpoint).Port;
        }
    }
}
