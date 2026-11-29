using System.Text.Json;
using System.Text.Json.Nodes;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Xunit;

namespace Corfedo.Client.Tests;

public sealed class BoundaryTests
{
    [Fact]
    public async Task Malformed_collection_entries_are_protocol_failures_at_public_operation_boundaries()
    {
        var cases = new (byte[] Body, string Collection, Func<CorfedoClient, Task> Read)[]
        {
            (CorfedoWire.Serialize(new RepositoryPage { Repositories = [] }), "repositories", c => c.Repositories.ListAsync()),
            (CorfedoWire.Serialize(new ScopeNameSuggestions()), "matches", c => c.Scope.LookupAsync(new())),
            (CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete }), "results", c => c.Search.SearchAsync(Fixtures.Search)),
            (CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete }), "repositories", c => c.Search.SearchAsync(Fixtures.Search)),
            (CorfedoWire.Serialize(new CodeTreePage { Repository = Fixtures.Repository, Status = CodeReadStatus.Found }), "entries", c => c.Code.ListTreeAsync(new() { Repository = Fixtures.Repository })),
            (CorfedoWire.Serialize(new CodeSymbolPage { Repository = Fixtures.Repository, Path = Fixtures.Path, Status = CodeReadStatus.Found }), "symbols", c => c.Code.ListSymbolsAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path })),
            (CorfedoWire.Serialize(new CodeChunkResult { Repository = Fixtures.Repository, Path = Fixtures.Path, Status = CodeReadStatus.Found }), "chunks", c => c.Code.ReadChunksAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path })),
            (CorfedoWire.Serialize(new CodeSymbolLookupPage { Status = CodeSearchStatus.Complete }), "matches", c => c.Symbols.LookupAsync(new() { Name = "Search" })),
            (CorfedoWire.Serialize(new CodeCompletions { Status = CodeSearchStatus.Complete }), "suggestions", c => c.Completions.GetAsync(new() { Field = CodeCompletionField.Symbol, Prefix = "Sea" }))
        };
        foreach (var item in cases)
        {
            var document = JsonNode.Parse(item.Body)!;
            document[item.Collection] = new JsonArray((JsonNode?)null);
            var handler = new ScriptedHandler((request, _) => Task.FromResult(Fixtures.Response(
                request.RequestUri!.AbsolutePath.EndsWith("/connection", StringComparison.Ordinal)
                    ? Fixtures.Connection() : System.Text.Encoding.UTF8.GetBytes(document.ToJsonString()))));
            using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => item.Read(client));
            Assert.Equal(CorfedoFailure.ProtocolIncompatible, error.Failure);
        }
        var chunks = new CodeChunkResult { Repository = Fixtures.Repository, Path = Fixtures.Path, Status = CodeReadStatus.Found, Chunks =
            [new() { Bytes = new() { Start = 0, End = 1 }, Lines = new() { Start = 1, End = 1 }, Content = "x", Highlights = [null!] }] };
        var malformed = JsonSerializer.SerializeToUtf8Bytes(chunks, CorfedoJson.Context.CodeChunkResult);
        var bodyHandler = new ScriptedHandler((request, _) => Task.FromResult(Fixtures.Response(
            request.RequestUri!.AbsolutePath.EndsWith("/connection", StringComparison.Ordinal) ? Fixtures.Connection() : malformed)));
        using var reader = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), bodyHandler);
        var nested = await Assert.ThrowsAsync<CorfedoClientException>(() => reader.Code.ReadChunksAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path }));
        Assert.Equal(CorfedoFailure.ProtocolIncompatible, nested.Failure);
    }

    [Fact]
    public async Task Invalid_in_memory_request_models_are_rejected_before_sending()
    {
        var handler = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(Fixtures.Connection())));
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        foreach (var request in new[] { Fixtures.Search with { Options = null! }, Fixtures.Search with { Query = null! },
            Fixtures.Search with { Scope = new() { Repositories = [null!] } } })
        {
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Search.SearchAsync(request));
            Assert.Equal(CorfedoFailure.InvalidRequest, error.Failure);
        }
        await Assert.ThrowsAsync<ArgumentNullException>(() => client.Search.SearchAsync(null!));
        Assert.Equal(0, handler.Calls);
    }
}
