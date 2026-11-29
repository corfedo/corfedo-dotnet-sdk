using System.Net;
using System.Text;
using Corfedo.Client.Authentication;
using Corfedo.Client.Http;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Xunit;

namespace Corfedo.Client.Tests;

public class HttpTests
{
    [Fact]
    public async Task Complete_read_catalogue_preserves_scope_pins_and_partial_results()
    {
        foreach (var operation in new[] { "connection", "repositories", "scope/lookup", "search", "code/file", "code/tree", "code/symbols", "code/chunks", "symbols/lookup", "completions" })
        {
        var calls = new List<(string Path, HttpMethod Method, byte[] Body)>();
        var handler = new ScriptedHandler(async (request, ct) =>
        {
            Assert.Equal("opaque-test-credential", request.Headers.Authorization!.Parameter);
            Assert.Equal("Bearer", request.Headers.Authorization.Scheme);
            Assert.False(request.Headers.Contains("X-Tenant-ID"));
            Assert.Equal("acme.corfedo.example", request.RequestUri!.Host);
            var body = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(ct);
            calls.Add((request.RequestUri.PathAndQuery, request.Method, body));
            var path = request.RequestUri.AbsolutePath["/api/v1/".Length..];
            return Fixtures.Response(path switch
            {
                "connection" => Fixtures.Connection(),
                "repositories" => CorfedoWire.Serialize(new RepositoryPage { Repositories = [] }),
                "scope/lookup" => CorfedoWire.Serialize(new ScopeNameSuggestions()),
                "search" => CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Partial, Continuation = "opaque-cursor", OutputTruncated = true }),
                "code/file" => CorfedoWire.Serialize(new CodeFileResult { Repository = Fixtures.Repository, Path = Fixtures.Path, Status = CodeReadStatus.Stale, CurrentRevision = Fixtures.Revision }),
                "code/tree" => CorfedoWire.Serialize(new CodeTreePage { Repository = Fixtures.Repository, Status = CodeReadStatus.Found }),
                "code/symbols" => CorfedoWire.Serialize(new CodeSymbolPage { Repository = Fixtures.Repository, Path = Fixtures.Path, Status = CodeReadStatus.Found }),
                "code/chunks" => CorfedoWire.Serialize(new CodeChunkResult { Repository = Fixtures.Repository, Path = Fixtures.Path, Status = CodeReadStatus.Found }),
                "symbols/lookup" => CorfedoWire.Serialize(new CodeSymbolLookupPage { Status = CodeSearchStatus.Unavailable }),
                "completions" => CorfedoWire.Serialize(new CodeCompletions { Status = CodeSearchStatus.Complete }),
                _ => throw new InvalidOperationException("Unexpected route.")
            });
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        switch (operation)
        {
            case "connection": await client.Connection.GetAsync(); break;
            case "repositories": await client.Repositories.ListAsync(100, "page/one+="); break;
            case "scope/lookup": await client.Scope.LookupAsync(new()); break;
            case "search":
                var page = await client.Search.SearchAsync(Fixtures.Search);
                Assert.Equal(CodeSearchStatus.Partial, page.Status);
                Assert.Equal("opaque-cursor", page.Continuation);
                Assert.True(page.OutputTruncated);
                break;
            case "code/file": Assert.Equal(CodeReadStatus.Stale, (await client.Code.ReadFileAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path, Revision = "abcdef0" })).Status); break;
            case "code/tree": await client.Code.ListTreeAsync(new() { Repository = Fixtures.Repository }); break;
            case "code/symbols": await client.Code.ListSymbolsAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path }); break;
            case "code/chunks": await client.Code.ReadChunksAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path }); break;
            case "symbols/lookup": await client.Symbols.LookupAsync(new() { Name = "Search" }); break;
            case "completions": await client.Completions.GetAsync(new() { Field = CodeCompletionField.Symbol, Prefix = "Sea" }); break;
        }
        Assert.Single(calls);
        Assert.Equal("/api/v1/" + operation + (operation == "repositories" ? "?limit=100&cursor=page%2Fone%2B%3D" : ""), calls[0].Path);
        Assert.Equal(operation is "connection" or "repositories" ? HttpMethod.Get : HttpMethod.Post, calls[0].Method);
        if (operation is not ("connection" or "repositories"))
        {
            Assert.NotEmpty(calls[0].Body);
            Assert.DoesNotContain("tenantId", Encoding.UTF8.GetString(calls[0].Body));
        }
    }
    }

    [Fact]
    public async Task Changed_credential_binding_is_rejected_before_send()
    {
        var handler = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(Fixtures.Connection())));
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new ChangingCredential(), new(), handler);
        await client.Connection.GetAsync();
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync());
        Assert.Equal(CorfedoFailure.ConnectionMismatch, error.Failure);
        Assert.Equal(1, handler.Calls);
    }

    private sealed class ChangingCredential : ICorfedoCredential
    {
        private int calls;
        public ValueTask<AccessTokenLease> AcquireAsync(CancellationToken ct) => ValueTask.FromResult(new AccessTokenLease("opaque",
            ++calls == 1 ? Fixtures.Binding : Fixtures.Binding with { TenantId = Guid.NewGuid() }, DateTimeOffset.UtcNow.AddHours(1)));
    }

    [Fact]
    public async Task File_read_rejects_a_response_for_another_path()
    {
        var handler = new ScriptedHandler((request, _) => Task.FromResult(Fixtures.Response(
            request.RequestUri!.AbsolutePath.EndsWith("/connection", StringComparison.Ordinal)
                ? Fixtures.Connection()
                : CorfedoWire.Serialize(new CodeFileResult
                {
                    Repository = Fixtures.Repository, Path = "src/Other.cs", Revision = Fixtures.Revision, Status = CodeReadStatus.NotFound
                }))));
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Code.ReadFileAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path }));
        Assert.Equal(CorfedoFailure.ProtocolIncompatible, error.Failure);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task Server_error_retains_retry_and_correlation_without_body_text()
    {
        var correlation = Guid.NewGuid();
        var handler = new ScriptedHandler((_, _) =>
        {
            var response = Fixtures.Response($$"""{"code":"unavailable","message":"SECRET_BODY","correlationId":"{{correlation}}","retryAfterSeconds":3}""", HttpStatusCode.ServiceUnavailable);
            response.Headers.Add("X-Correlation-ID", correlation.ToString());
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(5));
            return Task.FromResult(response);
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync());
        Assert.Equal(CorfedoFailure.ServiceUnavailable, error.Failure);
        Assert.Equal(correlation, error.CorrelationId);
        Assert.Equal(TimeSpan.FromSeconds(5), error.RetryAfter);
        Assert.DoesNotContain("SECRET_BODY", error.ToString());
        Assert.Null(error.InnerException);
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(502, "text/html", "<html>Bad Gateway</html>", CorfedoFailure.ServiceUnavailable)]
    [InlineData(503, "application/json", "{\"message\":\"busy\"}", CorfedoFailure.ServiceUnavailable)]
    [InlineData(504, "text/plain", "timeout", CorfedoFailure.ServiceUnavailable)]
    [InlineData(500, "text/html", "<html>error</html>", CorfedoFailure.ProtocolIncompatible)]
    [InlineData(418, "text/html", "<html>teapot</html>", CorfedoFailure.ProtocolIncompatible)]
    public async Task A_gateway_status_without_a_corfedo_error_is_unavailable_and_reads_are_not_retried(
        int status, string media, string body, CorfedoFailure expected)
    {
        var handler = new ScriptedHandler((_, _) =>
        {
            var response = Fixtures.Response(body, (HttpStatusCode)status);
            response.Content.Headers.ContentType = new(media);
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(2));
            return Task.FromResult(response);
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync());
        Assert.Equal((expected, null, (HttpStatusCode)status), (error.Failure, error.ServerCode, error.StatusCode));
        Assert.Equal(expected == CorfedoFailure.ServiceUnavailable ? TimeSpan.FromSeconds(2) : null, error.RetryAfter);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task A_gateway_status_with_a_corfedo_error_keeps_its_mapping()
    {
        var handler = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(
            $$"""{"code":"deadline_exceeded","message":"m","correlationId":"{{Guid.NewGuid()}}"}""", HttpStatusCode.GatewayTimeout)));
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync());
        Assert.Equal((CorfedoFailure.DeadlineExceeded, "deadline_exceeded"), (error.Failure, error.ServerCode));

        handler = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(
            $$"""{"code":"internal","message":"m","correlationId":"{{Guid.NewGuid()}}"}""", HttpStatusCode.BadGateway)));
        using var unknown = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        Assert.Equal(CorfedoFailure.ProtocolIncompatible, (await Assert.ThrowsAsync<CorfedoClientException>(() => unknown.Connection.GetAsync())).Failure);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "repository_not_found", CorfedoFailure.ReferenceUnavailable)]
    [InlineData(HttpStatusCode.BadRequest, "ambiguous_repository", CorfedoFailure.InvalidRequest)]
    public async Task Repository_name_failures_keep_their_code_and_candidates(HttpStatusCode status, string code, CorfedoFailure expected)
    {
        var handler = new ScriptedHandler((request, _) => Task.FromResult(request.Method == HttpMethod.Get
            ? Fixtures.Response(Fixtures.Connection())
            : Fixtures.Response($$"""{"code":"{{code}}","message":"m","correlationId":"{{Guid.NewGuid()}}","candidates":["github.com/a/x","gitlab.com/a/x"]}""", status)));
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Code.ReadFileAsync(new() { Repository = "a/x", Path = Fixtures.Path }));
        Assert.Equal(expected, error.Failure); Assert.Equal(code, error.ServerCode);
        Assert.Equal(["github.com/a/x", "gitlab.com/a/x"], error.Candidates!);
    }

    [Fact]
    public async Task Invalid_transport_results_never_become_an_empty_success()
    {
        foreach (var (status, media, body) in new[] {
            (302, "application/json", "{}"), (200, "text/html", "<html>secret</html>"),
            (200, "application/json", "{\"actorId\":"), (200, "application/json", "{}") })
        {
        var handler = new ScriptedHandler((_, _) =>
        {
            var response = Fixtures.Response(body, (HttpStatusCode)status);
            response.Content.Headers.ContentType = new(media);
            return Task.FromResult(response);
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync());
        Assert.Equal(CorfedoFailure.ProtocolIncompatible, error.Failure);
        Assert.Equal(1, handler.Calls);
    }
    }
}
