using System.Net;
using Corfedo.Client;
using Corfedo.Client.Authentication;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;
using Microsoft.Extensions.AI;
using Xunit;

namespace Corfedo.Extensions.AI.Tests;

public class FailureTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest)]
    public async Task FailuresAreSafeAndNotEmptySuccess(HttpStatusCode status)
    {
        var correlation = Guid.NewGuid();
        using var client = await ToolsFixture.Open((_, _) =>
        {
            var response = Fixtures.Response(System.Text.Encoding.UTF8.GetBytes($"{{\"code\":\"InvalidRequest\",\"message\":\"opaque-test-token raw secret body\",\"correlationId\":\"{correlation}\",\"retryAfterSeconds\":9}}"), status);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(9)); return Task.FromResult(response);
        });
        var error = await Assert.ThrowsAsync<CorfedoAIToolException>(() => ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code"), "{\"query\":\"x\"}"));
        Assert.DoesNotContain("secret", error.ToString()); Assert.DoesNotContain("opaque", error.ToString()); Assert.Null(error.InnerException);
        Assert.NotEmpty(error.Code); Assert.Equal(correlation, error.CorrelationId);
    }

    [Fact]
    public async Task AmbiguousRepositoryNamesTheCandidates()
    {
        using var client = await ToolsFixture.Open((_, _) => Task.FromResult(Fixtures.Response(
            $$"""{"code":"ambiguous_repository","message":"m","correlationId":"{{Guid.NewGuid()}}","candidates":["github.com/a/x","gitlab.com/a/x"]}""", HttpStatusCode.BadRequest)));
        var error = await Assert.ThrowsAsync<CorfedoAIToolException>(() => ToolsFixture.Invoke(ToolsFixture.Tool(client, "read_file"), "{\"repo\":\"a/x\",\"path\":\"x\"}"));
        Assert.Equal("ambiguous_repository", error.Code);
        Assert.Equal(["github.com/a/x", "gitlab.com/a/x"], error.Candidates!);
        Assert.Contains("github.com/a/x, gitlab.com/a/x", error.Message);
    }

    [Theory]
    [InlineData("""["github.com/b/x"]""", true)]
    [InlineData("[]", false)]
    public async Task UnknownRepositoryPointsToTheCandidatesWhenThereAreAny(string candidates, bool named)
    {
        using var client = await ToolsFixture.Open((_, _) => Task.FromResult(Fixtures.Response(
            $$"""{"code":"repository_not_found","message":"m","correlationId":"{{Guid.NewGuid()}}","candidates":{{candidates}}}""", HttpStatusCode.NotFound)));
        var error = await Assert.ThrowsAsync<CorfedoAIToolException>(() => ToolsFixture.Invoke(ToolsFixture.Tool(client, "read_file"), "{\"repo\":\"a/x\",\"path\":\"x\"}"));
        Assert.Equal("repository_not_found", error.Code);
        Assert.Equal(named, error.Message.Contains("candidate names", StringComparison.Ordinal));
        Assert.Equal(named, error.Message.Contains("Candidates: github.com/b/x.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task OversizeResultDoesNotDeliverSkippingCursor()
    {
        using var client = await ToolsFixture.Open((_, _) => Task.FromResult(Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete,
            Continuation = "skipping-cursor", Results = [new CodeFileSearchResult { Repository = Fixtures.Repository, RepositoryId = 5, Path = "x", Revision = Fixtures.Revision, ContentMatch = new() { Ranges = [new() { Start = 0, End = 1 }], Chunks = [new() { Bytes = new() { Start = 0, End = 2048 }, Lines = new() { Start = 1, End = 1 }, Content = new string('a', 2048) }] } }] }))));
        var error = await Assert.ThrowsAsync<CorfedoAIToolException>(() => ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code", 1024), "{\"query\":\"x\"}"));
        Assert.Equal("OutputTooLarge", error.Code); Assert.DoesNotContain("skipping-cursor", error.Message);
    }

    [Fact]
    public async Task CancellationReachesSdkAndCancelledCreationIsNotNeeded()
    {
        using var cancellation = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = await ToolsFixture.Open(async (_, ct) => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); throw new Exception("unreachable"); });
        var invocation = ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code"), "{\"query\":\"x\"}", cancellation.Token);
        await started.Task; cancellation.Cancel(); await Assert.ThrowsAnyAsync<OperationCanceledException>(() => invocation);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code"), "{\"query\":\"x\"}", cancellation.Token));
    }

    [Fact]
    public async Task DifferentAuthenticatedClientsNeverShareToolsOrCredentials()
    {
        Task<CorfedoClient> Open(string token, string name, ConnectionBinding binding) => Task.FromResult(new CorfedoClient(binding.ApiBaseUri,
            new NamedCredential(token, binding), new(), new ScriptedHandler((request, _) =>
            {
                Assert.Equal(token, request.Headers.Authorization!.Parameter);
                return Task.FromResult(Fixtures.Response(request.RequestUri!.AbsolutePath.EndsWith("connection", StringComparison.Ordinal)
                    ? Fixtures.Connection(binding) : CorfedoWire.Serialize(new RepositoryPage { Repositories = [new() { RepositoryId = 1, Name = name }] })));
            })));
        using var first = await Open("first-token", "first", Fixtures.Binding);
        using var second = await Open("second-token", "second", Fixtures.Binding with { TenantId = Guid.NewGuid(), ClientConnectionId = Guid.NewGuid() });
        var results = await Task.WhenAll(ToolsFixture.Invoke(ToolsFixture.Tool(first, "list_repositories")), ToolsFixture.Invoke(ToolsFixture.Tool(second, "list_repositories")));
        Assert.Equal("first", results[0].GetProperty("repos")[0].GetProperty("name").GetString());
        Assert.Equal("second", results[1].GetProperty("repos")[0].GetProperty("name").GetString());
    }
    private sealed class NamedCredential(string token, ConnectionBinding binding) : ICorfedoCredential
    {
        public ValueTask<AccessTokenLease> AcquireAsync(CancellationToken cancellationToken) => ValueTask.FromResult(new AccessTokenLease(token, binding, DateTimeOffset.UtcNow.AddHours(1)));
    }
}
