using System.Text.Json;
using Corfedo.Client;
using Corfedo.Client.Tests;
using Microsoft.Extensions.AI;
using Xunit;

namespace Corfedo.Extensions.AI.Tests;

internal static class ToolsFixture
{
    internal static Task<CorfedoClient> Open(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> reply) =>
        Task.FromResult(new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), new ScriptedHandler((request, ct) =>
            request.RequestUri!.AbsolutePath.EndsWith("/connection", StringComparison.Ordinal)
                ? Task.FromResult(Fixtures.Response(Fixtures.Connection())) : reply(request, ct))));
    internal static AIFunction Tool(CorfedoClient client, string name, int maximumBytes = 524288) => client.GetAITools(new()
    { Groups = CorfedoAIToolGroups.None, Tools = [name], MaximumResultBytes = maximumBytes }).Single();
    internal static async Task<JsonElement> Invoke(AIFunction tool, string arguments = "{}", CancellationToken ct = default)
    {
        using var document = JsonDocument.Parse(arguments);
        var args = new AIFunctionArguments(document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value.Clone()));
        return Assert.IsType<JsonElement>(await tool.InvokeAsync(args, ct));
    }
    internal static string Address => $"\"repo\":\"{Fixtures.Repository}\",\"path\":\"{Fixtures.Path}\"";
}
