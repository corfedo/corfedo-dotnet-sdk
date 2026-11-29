using System.Runtime.CompilerServices;
using System.Text.Json;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Xunit;
using FunctionCallContent = Microsoft.Extensions.AI.FunctionCallContent;
using FunctionResultContent = Microsoft.Extensions.AI.FunctionResultContent;

namespace Corfedo.Extensions.AI.Tests;

public class FrameworkBridgeTests
{
    [Theory]
    [InlineData("meai")]
    [InlineData("semantic-kernel")]
    [InlineData("agent-framework")]
    public async Task RealBridgeInvokesSdkAndReturnsFinalResponse(string framework)
    {
        var httpCalls = 0;
        using var client = await ToolsFixture.Open((request, _) =>
        {
            Assert.EndsWith("/repositories?limit=1", request.RequestUri!.AbsoluteUri); httpCalls++;
            return Task.FromResult(Fixtures.Response(CorfedoWire.Serialize(new RepositoryPage
                { Repositories = [new() { RepositoryId = long.MaxValue, Name = "sample" }], NextCursor = long.MaxValue.ToString(System.Globalization.CultureInfo.InvariantCulture) })));
        });
        var functions = client.GetAITools(new() { Groups = CorfedoAIToolGroups.None, Tools = ["list_repositories"] });
        var model = new ScriptedModel();
        string? final;
        switch (framework)
        {
            case "meai":
                using (var invoking = model.AsBuilder().UseFunctionInvocation().Build())
                    final = (await invoking.GetResponseAsync("Find a repository", new() { Tools = [.. functions] })).Text;
                break;
            case "semantic-kernel":
                // AsChatCompletionService adapts chat turns; this MEAI middleware is the only invocation loop.
                using (var invoking = model.AsBuilder().UseFunctionInvocation().Build())
                {
                    var kernel = new Kernel();
                    kernel.Plugins.AddFromFunctions("corfedo", functions.Select(f => f.AsKernelFunction()));
                    var history = new ChatHistory(); history.AddUserMessage("Find a repository");
                    var response = await invoking.AsChatCompletionService().GetChatMessageContentAsync(history,
                        new PromptExecutionSettings { FunctionChoiceBehavior = FunctionChoiceBehavior.Auto() }, kernel);
                    final = response.Content;
                }
                break;
            case "agent-framework":
                var agent = new ChatClientAgent(model, tools: [.. functions]);
                final = (await agent.RunAsync("Find a repository")).Text;
                break;
            default: throw new Exception("Unknown framework");
        }
        Assert.Equal("Found sample.", final); Assert.Equal(2, model.Calls); Assert.Equal(1, httpCalls);
    }
}

internal sealed class ScriptedModel : IChatClient
{
    internal int Calls { get; private set; }
    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested(); Calls++;
        if (Calls == 1)
        {
            var function = Assert.Single(options!.Tools!.OfType<AIFunction>());
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                [new FunctionCallContent("call-1", function.Name, new Dictionary<string, object?> { ["limit"] = 1 })]))
            { FinishReason = ChatFinishReason.ToolCalls });
        }
        Assert.Equal(2, Calls);
        var result = Assert.Single(messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>());
        Assert.Equal("call-1", result.CallId); Assert.Null(result.Exception);
        var json = result.Result switch { JsonElement e => e.GetRawText(), string s => s, _ => throw new Exception("Unexpected tool result") };
        Assert.Contains("sample", json); Assert.Contains(long.MaxValue.ToString(), json); Assert.DoesNotContain("opaque", json);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "Found sample.")) { FinishReason = ChatFinishReason.Stop });
    }
    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var update in (await GetResponseAsync(messages, options, cancellationToken)).ToChatResponseUpdates()) yield return update;
    }
    public object? GetService(Type serviceType, object? serviceKey = null) => serviceType == typeof(IChatClient) ? this : null;
    public void Dispose() { }
}
