using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using Corfedo.Client.Authentication;
using Xunit;

namespace Corfedo.Client.Tests;

public sealed class DiscoveryTests
{
    private static string Metadata(string issuer = "https://acme.corfedo.example/", string resource = "https://acme.corfedo.example/api")
        => $"{{\"issuer\":\"{issuer}\",\"resource\":\"{resource}\"}}";

    [Fact]
    public async Task Browser_login_discovers_configuration_and_pins_the_workspace_verified_by_the_api()
    {
        await AuthScenarios.HumanAsync(discover: true);
        var error = await Assert.ThrowsAsync<CorfedoClientException>(() => AuthScenarios.HumanAsync(true, Guid.NewGuid()));
        Assert.Equal(CorfedoFailure.ConnectionMismatch, error.Failure);
    }

    [Fact]
    public async Task Discovery_rejects_missing_metadata_redirects_and_insecure_advertised_identities()
    {
        foreach (var response in new[]
        {
            Fixtures.Response("{}"), Fixtures.Response(Metadata("http://acme.corfedo.example/")),
            Fixtures.Response(Metadata(), HttpStatusCode.Redirect), Fixtures.Response("{}", HttpStatusCode.NotFound)
        })
        {
            var handler = new ScriptedHandler((request, _) =>
            {
                Assert.Equal("https://acme.corfedo.example/api/v1/authentication", request.RequestUri!.AbsoluteUri);
                Assert.Null(request.Headers.Authorization);
                return Task.FromResult(response);
            });
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => CorfedoAuthentication.DiscoverCoreAsync(
                Fixtures.Binding.ApiBaseUri, new(), handler, default));
            Assert.Equal(CorfedoFailure.ProtocolIncompatible, error.Failure);
            Assert.Equal(1, handler.Calls);
        }
    }

    [Fact]
    public async Task Discovery_warns_when_the_workspace_has_moved()
    {
        const string moved = "https://renamed.corfedo.example/";
        var listener = new RecordingListener();
        Trace.Listeners.Add(listener);
        try
        {
            var handler = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(Metadata(moved, moved + "api"))));
            var result = await CorfedoAuthentication.DiscoverCoreAsync(Fixtures.Binding.ApiBaseUri, new(), handler, default);
            Assert.Equal(moved, result.Issuer);
        }
        finally { Trace.Listeners.Remove(listener); }
        Assert.Contains(listener.Messages, message => message.Contains($"now at {moved}", StringComparison.Ordinal));
    }

    private sealed class RecordingListener : TraceListener
    {
        public System.Collections.Concurrent.ConcurrentQueue<string> Messages { get; } = new();
        public override void Write(string? message) { }
        public override void WriteLine(string? message) { if (message is not null) Messages.Enqueue(message); }
    }

    [Fact]
    public async Task OAuth_deadlines_are_typed_and_caller_cancellation_remains_cancellation()
    {
        var credentials = new CorfedoCredentials
        {
            Binding = Fixtures.Binding, AccessToken = "old", RefreshToken = "refresh", ExpiresAt = DateTimeOffset.UtcNow
        };
        var options = new CorfedoClientOptions { RequestTimeout = TimeSpan.FromMilliseconds(40) };
        var delay = new ScriptedHandler(async (_, ct) => { await Task.Delay(Timeout.InfiniteTimeSpan, ct); throw new Exception(); });
        var refresh = await Assert.ThrowsAsync<CorfedoClientException>(() => CorfedoAuthentication.RefreshCoreAsync(
            credentials, options, delay, AuthScenarios.Configuration(), default));
        Assert.Equal(CorfedoFailure.DeadlineExceeded, refresh.Failure);
        using var caller = new CancellationTokenSource();
        var cancel = new ScriptedHandler(async (_, ct) => { caller.Cancel(); await Task.Delay(Timeout.InfiniteTimeSpan, ct); throw new Exception(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CorfedoAuthentication.RefreshCoreAsync(
            credentials, options, cancel, AuthScenarios.Configuration(), caller.Token));
    }
    [Fact]
    public async Task OAuth_body_deadlines_are_typed_and_wrapped_transport_failures_remain_ambiguous()
    {
        var credentials = new CorfedoCredentials { Binding = Fixtures.Binding, AccessToken = "old", RefreshToken = "refresh", ExpiresAt = DateTimeOffset.UtcNow };
        foreach (var blocked in new[] { false, true })
        {
            var handler = new ScriptedHandler((_, _) =>
            {
                var response = Fixtures.Response("{}");
                response.Content = new StreamContent(new BrokenBody(blocked));
                response.Content.Headers.ContentType = new("application/json");
                return Task.FromResult(response);
            });
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => CorfedoAuthentication.RefreshCoreAsync(credentials,
                new() { RequestTimeout = blocked ? TimeSpan.FromMilliseconds(100) : TimeSpan.FromSeconds(2) }, handler, AuthScenarios.Configuration(), default));
            Assert.Equal(blocked ? CorfedoFailure.DeadlineExceeded : CorfedoFailure.ServiceUnavailable, error.Failure);
        }
    }

    private sealed class BrokenBody(bool blocked) : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        {
            if (blocked) await Task.Delay(Timeout.InfiniteTimeSpan, ct);
            throw new IOException("Synthetic body failure.");
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct)
            => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
    }

}
