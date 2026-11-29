using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Corfedo.Client.Authentication;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Corfedo.Client.Tests;

public sealed class LazyCredentialTests
{
    private static CorfedoApiKey Key()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return CorfedoApiKey.FromJson(AuthScenarios.ApiKeyJson(new ECDsaSecurityKey(ec) { KeyId = "key" }));
    }
    private static HttpResponseMessage Token() => Fixtures.Response("{\"access_token\":\"service-token\",\"expires_in\":3600,\"token_type\":\"DPoP\"}");
    private static HttpResponseMessage Api(HttpRequestMessage request) => request.RequestUri!.AbsolutePath.Split('/').Last() switch
    {
        "authentication" => Fixtures.Response(AuthScenarios.Metadata),
        "connection" => Fixtures.Response(Fixtures.Connection(dpopBound: request.Headers.Authorization?.Scheme == "DPoP",
            kind: request.Headers.Authorization?.Scheme == "DPoP" ? "apiKey" : "interactive")),
        "repositories" => Fixtures.Response("{\"repositories\":[]}"),
        _ => throw new Exception("Unexpected route.")
    };
    private static CorfedoCredentials Session(ConnectionBinding? binding = null) => new()
    { Binding = binding ?? Fixtures.Binding, AccessToken = "human-token", ExpiresAt = DateTimeOffset.UtcNow.AddHours(2) };

    [Fact]
    public async Task First_operations_connect_once_and_preserve_request_order()
    {
        var calls = new ConcurrentQueue<string>();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var api = new ScriptedHandler(async (request, ct) =>
        {
            var path = request.RequestUri!.AbsolutePath.Split('/').Last(); calls.Enqueue(path);
            if (path == "authentication") { Assert.Null(request.Headers.Authorization); started.SetResult(); await release.Task.WaitAsync(ct); }
            return Api(request);
        });
        var oauth = new ScriptedHandler((_, _) => { calls.Enqueue("token"); return Task.FromResult(Token()); });
        using var client = AuthScenarios.ApiKey(Key(), api, oauth);
        Assert.Empty(calls);
        var first = client.Repositories.ListAsync();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = client.Repositories.ListAsync();
        release.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(new[] { "authentication", "token", "connection", "repositories", "repositories" }, calls.ToArray());
        await client.Repositories.ListAsync(); Assert.Equal(1, oauth.Calls);
    }

    [Theory]
    [InlineData("discovery")] [InlineData("invalid_client")] [InlineData("client")] [InlineData("resource")] [InlineData("expired")]
    public async Task Failed_first_connect_caches_nothing(string fault)
    {
        var failed = false;
        var api = new ScriptedHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath.Split('/').Last();
            if (!failed && path == "authentication" && fault == "discovery")
            { failed = true; return Task.FromResult(Fixtures.Response("{}", HttpStatusCode.ServiceUnavailable)); }
            if (!failed && path == "connection" && fault is "client" or "resource" or "expired")
            {
                failed = true;
                var binding = fault == "client" ? Fixtures.Binding with { ClientId = "wrong" }
                    : fault == "resource" ? Fixtures.Binding with { Resource = "https://wrong.example/" } : Fixtures.Binding;
                var node = JsonNode.Parse(Fixtures.Connection(binding, dpopBound: true, kind: "apiKey"))!;
                if (fault == "expired") node["expiresAt"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
                return Task.FromResult(Fixtures.Response(node.ToJsonString()));
            }
            return Task.FromResult(Api(request));
        });
        var oauth = new ScriptedHandler((_, _) =>
        {
            if (!failed && fault == "invalid_client")
            { failed = true; return Task.FromResult(Fixtures.Response("{\"error\":\"invalid_client\"}", HttpStatusCode.BadRequest)); }
            return Task.FromResult(Token());
        });
        using var client = AuthScenarios.ApiKey(Key(), api, oauth);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Repositories.ListAsync());
        Assert.Equal(fault switch { "discovery" => CorfedoFailure.ServiceUnavailable, "invalid_client" or "expired" => CorfedoFailure.AuthenticationRequired,
            _ => CorfedoFailure.ConnectionMismatch }, error.Failure);
        await client.Repositories.ListAsync();
        Assert.True(failed);
        Assert.Equal(fault == "discovery" ? 1 : 2, oauth.Calls);
        Assert.Equal(fault == "discovery" || fault == "invalid_client" ? 4 : 5, api.Calls);
    }

    [Fact]
    public async Task Cancelled_gate_holder_does_not_cancel_the_waiter()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var discoveries = 0;
        var api = new ScriptedHandler(async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/authentication", StringComparison.Ordinal) && ++discoveries == 1)
            { started.SetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); }
            return Api(request);
        });
        var oauth = new ScriptedHandler((_, _) => Task.FromResult(Token()));
        using var client = AuthScenarios.ApiKey(Key(), api, oauth);
        using var caller = new CancellationTokenSource();
        var first = client.Repositories.ListAsync(cancellationToken: caller.Token);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var waiter = client.Repositories.ListAsync(); caller.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first);
        await waiter; Assert.Equal(2, discoveries); Assert.Equal(1, oauth.Calls);
    }

    [Fact]
    public async Task Session_inspection_is_lazy_and_full_mismatch_is_terminal()
    {
        foreach (var mismatch in new[] { false, true })
        {
            var api = new ScriptedHandler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/connection", StringComparison.Ordinal)
                ? Fixtures.Response(Fixtures.Connection(mismatch ? Fixtures.Binding with { ActorId = Guid.NewGuid() } : Fixtures.Binding)) : Api(request)));
            var session = Session();
            using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new SessionCredential(session, new(), handler: api), new(), api);
            Assert.Equal(0, api.Calls);
            if (mismatch)
            {
                for (var i = 0; i < 2; i++)
                    Assert.Equal(CorfedoFailure.ConnectionMismatch, (await Assert.ThrowsAsync<CorfedoClientException>(() => client.Repositories.ListAsync())).Failure);
                Assert.Equal(1, api.Calls);
            }
            else
            {
                await client.Repositories.ListAsync(); await client.Repositories.ListAsync(); Assert.Equal(3, api.Calls);
            }
        }
    }

    [Fact]
    public async Task Sessions_require_complete_bindings_and_cannot_outlive_connection_expiry()
    {
        foreach (var binding in new[] { Fixtures.Binding with { TenantId = Guid.Empty }, Fixtures.Binding with { ActorId = Guid.Empty }, Fixtures.Binding with { ClientConnectionId = Guid.Empty } })
        {
            Assert.Throws<ArgumentException>(() => new CorfedoClient(Session(binding)));
            await Assert.ThrowsAsync<ArgumentException>(() => CorfedoAuthentication.VerifyAsync(Session(binding)));
        }
        var node = JsonNode.Parse(Fixtures.Connection())!; node["expiresAt"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
        var api = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(node.ToJsonString())));
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new SessionCredential(Session(), new(), handler: api), new(), api);
        Assert.Equal(CorfedoFailure.AuthenticationRequired, (await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync())).Failure);
        using var expired = new CorfedoClient(Session() with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        Assert.Equal(CorfedoFailure.AuthenticationRequired, (await Assert.ThrowsAsync<CorfedoClientException>(() => expired.Connection.GetAsync())).Failure);
        Assert.Throws<ArgumentException>(() => new CorfedoClient(new Uri("http://acme.corfedo.example/"), Key()));
        Assert.Throws<ArgumentException>(() => new CorfedoClient(new Uri("https://acme.corfedo.example/"), Key(), new() { RequestTimeout = TimeSpan.Zero }));
    }

    [Fact]
    public async Task OAuth_connect_deadlines_preserve_the_failing_operation()
    {
        var api = new ScriptedHandler((request, _) => Task.FromResult(Api(request)));
        var blocked = new ScriptedHandler(async (_, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); throw new Exception(); });
        foreach (var configuration in new OpenIddict.Abstractions.OpenIddictConfiguration?[] { null, AuthScenarios.Configuration() })
        {
            var options = new CorfedoClientOptions { RequestTimeout = TimeSpan.FromMilliseconds(100) };
            using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new ApiKeyCredential(Fixtures.Binding.ApiBaseUri, Key(), options, api, blocked, configuration), options, api);
            Assert.Equal(CorfedoFailure.DeadlineExceeded, (await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync())).Failure);
        }
    }
}
