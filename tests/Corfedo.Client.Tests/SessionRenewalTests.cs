using System.Collections.Concurrent;
using Corfedo.Client.Authentication;
using Corfedo.Client.Models;
using Xunit;

namespace Corfedo.Client.Tests;

public sealed class SessionRenewalTests
{
    private static readonly Guid Run = Guid.Parse("cccccccc-0000-0000-0000-000000000001");

    private static CorfedoCredentials Session(TimeSpan lifetime, string token = "human-token") => new()
    { Binding = Fixtures.Binding, AccessToken = token, RefreshToken = "refresh", ExpiresAt = DateTimeOffset.UtcNow + lifetime };

    // Records each request's path and token; the connection route answers inspection, other routes come from the script.
    private static (ScriptedHandler Handler, ConcurrentQueue<(string Path, string? Token)> Requests) Api(
        Func<string, HttpResponseMessage>? route = null)
    {
        var requests = new ConcurrentQueue<(string, string?)>();
        var handler = new ScriptedHandler((request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath.Split('/').Last();
            requests.Enqueue((path, request.Headers.Authorization?.Parameter));
            return Task.FromResult(path switch
            {
                "connection" => Fixtures.Response(Fixtures.Connection()),
                "repositories" => Fixtures.Response("{\"repositories\":[]}"),
                _ => route!(path)
            });
        });
        return (handler, requests);
    }

    private static CorfedoClient Client(CorfedoCredentials session, CorfedoSessionRenewal renew, ScriptedHandler api) =>
        new(Fixtures.Binding.ApiBaseUri, new SessionCredential(session, new(), renew, handler: api), new(), api);

    [Fact]
    public async Task An_expiring_session_is_renewed_once_for_concurrent_calls_and_requests_use_the_replacement()
    {
        var (api, requests) = Api();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var renewals = 0;
        using var client = Client(Session(TimeSpan.FromSeconds(10)), async (current, ct) =>
        {
            renewals++;
            Assert.Equal("human-token", current.AccessToken);
            await release.Task.WaitAsync(ct);
            return Session(TimeSpan.FromHours(1), "renewed-token");
        }, api);

        var calls = new[] { client.Repositories.ListAsync(), client.Repositories.ListAsync() };
        release.SetResult();
        await Task.WhenAll(calls);

        Assert.Equal(1, renewals);
        Assert.All(requests, x => Assert.Equal("renewed-token", x.Token));
        Assert.Equal(["connection", "repositories", "repositories"], requests.Select(x => x.Path));
    }

    [Fact]
    public async Task A_failed_or_mismatched_renewal_fails_the_client_without_renewing_again()
    {
        var store = new InvalidOperationException("The session store is locked.");
        var cases = new (CorfedoSessionRenewal Renew, CorfedoFailure Failure)[]
        {
            ((_, _) => throw store, CorfedoFailure.ReauthorizationRequired),
            ((_, _) => ValueTask.FromResult(Session(TimeSpan.FromHours(1)) with { Binding = Fixtures.Binding with { ActorId = Guid.NewGuid() } }),
                CorfedoFailure.ConnectionMismatch)
        };
        foreach (var (renew, expected) in cases)
        {
            var (api, requests) = Api();
            var renewals = 0;
            using var client = Client(Session(TimeSpan.FromSeconds(10)), (current, ct) => { renewals++; return renew(current, ct); }, api);
            for (var i = 0; i < 2; i++)
            {
                var failure = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Repositories.ListAsync());
                Assert.Equal(expected, failure.Failure);
                if (expected == CorfedoFailure.ReauthorizationRequired) Assert.Same(store, failure.InnerException);
            }
            Assert.Equal(1, renewals);
            Assert.Empty(requests);
        }
    }

    [Fact]
    public async Task An_AI_stream_continues_after_credential_expiry_with_renewed_credentials()
    {
        var (api, requests) = Api(path => Fixtures.Events(path switch
        {
            "messages" => $$"""
                event: run.started
                data: {"type":"run.started","runId":"{{Run}}","conversationId":"{{Guid.NewGuid()}}","messageId":"{{Guid.NewGuid()}}","profileId":"{{Guid.NewGuid()}}"}

                event: run.status
                data: {"type":"run.status","sequence":"1","status":"running"}

                event: error
                data: {"type":"error","code":"credential_expired","message":"m","retryable":true}


                """,
            _ => """
                event: run.completed
                data: {"type":"run.completed","sequence":"2","outcome":"completed","answer":"Done","citations":{},"usage":{"inputTokens":"1","outputTokens":"1","cachedInputTokens":"0","modelCalls":1,"cost":{"amount":0,"currency":"USD","reported":0,"estimated":0}}}


                """
        }));
        var renewals = 0;
        // The session enters the renewal margin while the first connection is open.
        using var client = Client(Session(TimeSpan.FromSeconds(30.4)), (_, _) =>
        {
            renewals++;
            return ValueTask.FromResult(Session(TimeSpan.FromHours(1), "renewed-token"));
        }, api);
        client.Ai.RetryDelay = _ => TimeSpan.FromMilliseconds(600);

        var run = client.Ai.Stream(new() { ClientMessageId = Guid.NewGuid(), Text = "Long question" });
        await foreach (var _ in run) { }

        Assert.Equal((AiRunOutcome.Completed, "Done", 1), (run.Outcome, run.Answer!.Value.GetString(), renewals));
        Assert.Equal([("connection", "human-token"), ("messages", "human-token"), ("connection", "renewed-token"), ("events", "renewed-token")],
            requests.Select(x => (x.Path, x.Token)));
    }
}
