using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using Corfedo.Client.Ai;
using Corfedo.Client.Models;
using Xunit;

namespace Corfedo.Client.Tests;

public class AiTests
{
    private static readonly Guid Run = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid Conversation = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002");
    private static readonly Guid Message = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000003");
    private static readonly Guid Profile = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000004");
    private static readonly Guid Call = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000005");
    private static readonly SendAiMessage Ask = new() { ClientMessageId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000006"), Text = "How does shard selection work?" };

    private static readonly string Started =
        Event("run.started", $$"""{"type":"run.started","runId":"{{Run}}","conversationId":"{{Conversation}}","messageId":"{{Message}}","profileId":"{{Profile}}"}""");
    private const string Usage = """{"inputTokens":"10","outputTokens":"5","cachedInputTokens":"0","modelCalls":1,"cost":{"amount":0.25,"currency":"USD","reported":0.25,"estimated":0}}""";
    private static readonly string Completed = Event("run.completed",
        """{"type":"run.completed","sequence":"9","outcome":"completed","answer":"Shards are chosen by [rank](cite:c1).","citations":{"c1":{"kind":"file","repository":{"id":"7","name":"github.com/corfedo/corfedo-search"},"revision":"abc1234","path":"src/lib.rs"}},"usage":""" + Usage + "}", 9);
    private static readonly string Requires = Event("run.requires_action",
        $$"""{"type":"run.requires_action","sequence":"6","calls":[{"callId":"{{Call}}","name":"read_local","arguments":{"path":"a.txt"},"deadline":"2026-10-27T12:00:00Z"}]}""", 6);

    private static string Event(string type, string data, ulong? id = null) => $"event: {type}\n" + (id is { } x ? $"id: {x}\n" : "") + $"data: {data}\n\n";
    private static string Delta(ulong sequence, int step, string text) =>
        Event("text.delta", $$"""{"type":"text.delta","sequence":"{{sequence}}","step":{{step}},"text":"{{text}}"}""", sequence);
    private static string Status(ulong sequence, string status) =>
        Event("run.status", $$"""{"type":"run.status","sequence":"{{sequence}}","status":"{{status}}"}""", sequence);
    private static string Snapshot(ulong sequence, string status, string steps, string extra = "", string pending = "[]") =>
        Event("run.snapshot", $$"""{"type":"run.snapshot","runId":"{{Run}}","sequence":"{{sequence}}","status":"{{status}}","steps":{{steps}},"pendingCalls":{{pending}}{{extra}}}""", sequence);

    private sealed record Request(HttpMethod Method, string Path, string Accept, string Body);

    // Each request receives the next scripted response; a null stream body is a connection that drops after the given text.
    private static (CorfedoClient Client, List<Request> Requests) Client(params Func<HttpResponseMessage>[] responses)
    {
        var requests = new List<Request>();
        var handler = new ScriptedHandler(async (request, ct) =>
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            requests.Add(new(request.Method, request.RequestUri!.PathAndQuery, string.Join(",", request.Headers.Accept), body));
            return responses[requests.Count - 1]();
        });
        var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        client.Ai.RetryDelay = _ => TimeSpan.Zero;
        return (client, requests);
    }

    private static Func<HttpResponseMessage> Stream(string text, bool drop = false, bool hang = false) => () => Fixtures.Events(text, drop, hang);

    private static Func<HttpResponseMessage> Json(string text, HttpStatusCode status = HttpStatusCode.OK) => () => Fixtures.Response(text, status);
    private static Func<HttpResponseMessage> Failure(HttpStatusCode status, string code, string extra = "") =>
        Json($$"""{"code":"{{code}}","message":"m","correlationId":"{{Guid.NewGuid()}}"{{extra}}}""", status);

    private static async Task<List<AiRunEvent>> ReadAsync(AiRunStream stream)
    {
        var events = new List<AiRunEvent>();
        await foreach (var item in stream) events.Add(item);
        return events;
    }

    [Fact]
    public async Task A_streamed_message_yields_typed_events_and_its_answer_comes_from_run_completed()
    {
        var (client, requests) = Client(Stream(Started + ": heartbeat\n\n" + Status(1, "running") + Delta(2, 1, "Shards ") + Delta(3, 1, "are ranked")
            + Event("step.future", """{"type":"step.future"}""")
            + Event("step.completed", """{"type":"step.completed","sequence":"4","step":1,"finish":"stop"}""", 4) + Completed));
        using (client)
        {
            var run = client.Ai.Stream(Ask);
            var events = await ReadAsync(run);

            Assert.Equal(["run.started", "run.status", "text.delta", "text.delta", "step.completed", "run.completed"], events.Select(AiOperations.EventName));
            var request = Assert.Single(requests);
            Assert.Equal((HttpMethod.Post, "/api/v1/ai/messages", "text/event-stream"), (request.Method, request.Path, request.Accept));
            using (var body = JsonDocument.Parse(request.Body))
            {
                Assert.True(body.RootElement.GetProperty("stream").GetBoolean());
                Assert.Equal(Ask.ClientMessageId, body.RootElement.GetProperty("clientMessageId").GetGuid());
            }
            Assert.Equal((Run, Conversation, Message, Profile), (run.RunId, run.ConversationId, run.MessageId, run.ProfileId));
            Assert.Equal((AiRunStatus.Ended, AiRunOutcome.Completed, 9UL), (run.Status, run.Outcome, run.Sequence));
            Assert.Equal("Shards are chosen by [rank](cite:c1).", run.Answer!.Value.GetString());
            var citation = run.Citations!["c1"];
            Assert.Equal((AiCitationKind.File, 7L, "src/lib.rs"), (citation.Kind, citation.Repository!.Id, citation.Path));
            Assert.Equal((0.25m, 0m, 1), (run.Usage!.Cost.Reported, run.Usage.Cost.Estimated, run.Usage.ModelCalls));
            var step = Assert.Single(run.Steps);
            Assert.Equal((1, "Shards are ranked", true), (step.Step, step.Text, step.Committed));
            await Assert.ThrowsAsync<InvalidOperationException>(async () => await ReadAsync(run));
        }
    }

    [Fact]
    public async Task A_lost_start_is_sent_again_and_a_dropped_stream_reattaches_after_its_last_sequence()
    {
        var (client, requests) = Client(
            Stream("", drop: true),
            Stream(Started + Delta(1, 1, "Shards "), drop: true),
            Failure(HttpStatusCode.ServiceUnavailable, "unavailable"),
            Stream(Delta(2, 1, "are ranked") + Completed));
        using (client)
        {
            var run = client.Ai.Stream(Ask);
            var events = await ReadAsync(run);

            Assert.Equal(["run.started", "text.delta", "text.delta", "run.completed"], events.Select(AiOperations.EventName));
            Assert.Equal(["/api/v1/ai/messages", "/api/v1/ai/messages", $"/api/v1/ai/runs/{Run}/events?after=1", $"/api/v1/ai/runs/{Run}/events?after=1"],
                requests.Select(x => x.Path));
            Assert.Equal(requests[0].Body, requests[1].Body);
            Assert.Equal("Shards are ranked", Assert.Single(run.Steps).Text);
        }
    }

    [Fact]
    public async Task A_snapshot_after_a_reset_replaces_the_text_and_a_terminal_snapshot_ends_the_call()
    {
        var steps = """[{"step":1,"text":"Shards are","committed":true}]""";
        var (client, requests) = Client(
            Stream(Started + Delta(1, 1, "Shards ") + Delta(2, 2, "draft") + Event("text.discarded", """{"type":"text.discarded","sequence":"3","step":2}""", 3)
                + Event("error", """{"type":"error","code":"credential_expired","message":"m","retryable":true}""")),
            Stream(Snapshot(20, "ended", steps, $$""","outcome":"completedTruncated","answer":"Shards are","citations":{},"usage":{{Usage}}""")));
        using (client)
        {
            var run = client.Ai.Stream(Ask);
            var events = await ReadAsync(run);

            Assert.Equal(["run.started", "text.delta", "text.delta", "text.discarded", "run.snapshot"], events.Select(AiOperations.EventName));
            Assert.Equal($"/api/v1/ai/runs/{Run}/events?after=3", requests[1].Path);
            Assert.Equal((AiRunStatus.Ended, AiRunOutcome.CompletedTruncated, "Shards are"), (run.Status, run.Outcome, run.Answer!.Value.GetString()));
            Assert.Equal("Shards are", Assert.Single(run.Steps).Text);
        }
    }

    [Fact]
    public async Task Text_discarded_voids_the_step_and_later_steps()
    {
        var (client, _) = Client(Stream(Started + Delta(1, 1, "kept") + Event("step.completed", """{"type":"step.completed","sequence":"2","step":1,"finish":"toolCalls"}""", 2)
            + Delta(3, 2, "draft") + Delta(4, 3, "later") + Event("text.discarded", """{"type":"text.discarded","sequence":"5","step":2}""", 5) + Completed));
        using (client)
        {
            var run = client.Ai.Stream(Ask);
            await ReadAsync(run);
            Assert.Equal([(1, "kept", true)], run.Steps.Select(x => (x.Step, x.Text, x.Committed)));
        }
    }

    [Fact]
    public async Task A_message_call_owns_its_required_calls_and_a_reattach_only_observes_them()
    {
        var (client, requests) = Client(Stream(Started + Status(5, "waitingForClient") + Requires),
            Stream(Snapshot(6, "waitingForClient", "[]", pending: $$"""[{"callId":"{{Call}}","name":"read_local","arguments":{},"deadline":"2026-10-27T12:00:00Z"}]""") + Requires));
        using (client)
        {
            var send = client.Ai.Stream(Ask);
            await ReadAsync(send);
            var call = Assert.Single(send.RequiredCalls);
            Assert.Equal((Call, "read_local", "a.txt"), (call.CallId, call.Name, call.Arguments.GetProperty("path").GetString()));
            Assert.Equal(AiRunStatus.WaitingForClient, send.Status);

            var observer = client.Ai.Reattach(Run);
            await ReadAsync(observer);
            Assert.Empty(observer.RequiredCalls);
            Assert.Equal(Call, Assert.Single(observer.PendingCalls).CallId);
            Assert.Equal($"/api/v1/ai/runs/{Run}/events", requests[1].Path);
        }
    }

    [Fact]
    public async Task Tool_results_stream_their_outcomes_then_reattach_from_a_snapshot()
    {
        var outcomes = Event("tool_results.outcomes", $$"""{"type":"tool_results.outcomes","runId":"{{Run}}","outcomes":[{"callId":"{{Call}}","outcome":"accepted"}]}""");
        var (client, requests) = Client(Stream(outcomes, drop: true),
            Stream(Snapshot(6, "running", """[{"step":1,"text":"Reading","committed":true}]""") + Delta(7, 2, "Done") + Completed));
        using (client)
        {
            var run = client.Ai.StreamToolResults(Conversation, new() { Results = [new() { CallId = Call, Output = JsonDocument.Parse("""{"text":"hi"}""").RootElement }] });
            await ReadAsync(run);

            Assert.Equal($"/api/v1/ai/conversations/{Conversation}/tool-results", requests[0].Path);
            Assert.Equal($"/api/v1/ai/runs/{Run}/events", requests[1].Path);
            Assert.Equal(AiToolResultOutcome.Accepted, Assert.Single(run.ToolResultOutcomes!).Outcome);
            Assert.Equal((Run, Conversation, AiRunOutcome.Completed), (run.RunId!.Value, run.ConversationId!.Value, run.Outcome!.Value));
            Assert.Equal(["Reading", "Done"], run.Steps.Select(x => x.Text));
        }
    }

    [Fact]
    public async Task An_idle_stream_reconnects_and_failures_without_progress_end_the_call()
    {
        var (client, requests) = Client(Stream(Started + Delta(1, 1, "a"), hang: true), Stream(Completed));
        using (client)
        {
            client.Ai.IdleTimeout = TimeSpan.FromMilliseconds(100);
            var run = client.Ai.Stream(Ask);
            await ReadAsync(run);
            Assert.Equal($"/api/v1/ai/runs/{Run}/events?after=1", requests[1].Path);
            Assert.Equal(AiRunOutcome.Completed, run.Outcome);
        }

        var dropped = Enumerable.Repeat(Stream("", drop: true), 100).ToArray();
        (client, requests) = Client(dropped);
        using (client)
        {
            client.Ai.RetryDelay = _ => TimeSpan.FromMilliseconds(20);
            client.Ai.RecoveryBudget = TimeSpan.FromMilliseconds(150);
            var started = Stopwatch.GetTimestamp();
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => ReadAsync(client.Ai.Stream(Ask)));
            Assert.Equal(CorfedoFailure.TransportFailure, error.Failure);
            Assert.True(Stopwatch.GetElapsedTime(started) >= TimeSpan.FromMilliseconds(150));
            Assert.InRange(requests.Count, 2, 99);
        }
    }

    [Fact]
    public async Task A_proxy_error_page_is_retried_until_the_api_answers_and_a_longer_retry_after_ends_the_call()
    {
        static Func<HttpResponseMessage> Page(HttpStatusCode status, int? retryAfter = null) => () =>
        {
            var response = Fixtures.Response("<html><body>502 Bad Gateway</body></html>", status);
            response.Content.Headers.ContentType = new("text/html");
            if (retryAfter is { } seconds) response.Headers.RetryAfter = new(TimeSpan.FromSeconds(seconds));
            return response;
        };
        var (client, requests) = Client(
            Stream(Started + Delta(1, 1, "Shards "), drop: true),
            Page(HttpStatusCode.BadGateway), Page(HttpStatusCode.ServiceUnavailable), Page(HttpStatusCode.GatewayTimeout),
            Stream(Delta(2, 1, "are ranked") + Completed));
        using (client)
        {
            var run = client.Ai.Stream(Ask);
            await ReadAsync(run);
            Assert.Equal(AiRunOutcome.Completed, run.Outcome);
            Assert.Equal(5, requests.Count);
        }

        (client, requests) = Client(Page(HttpStatusCode.BadGateway, retryAfter: 60));
        using (client)
        {
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Ai.SendAsync(Ask));
            Assert.Equal((CorfedoFailure.ServiceUnavailable, null, TimeSpan.FromSeconds(60)), (error.Failure, error.ServerCode, error.RetryAfter));
            Assert.Single(requests);
        }
    }

    [Fact]
    public async Task Stream_errors_and_oversized_events_fail_the_call_with_typed_failures()
    {
        var (client, _) = Client(Stream(Started + Event("error", """{"type":"error","code":"permission_denied","message":"secret detail","retryable":false}""")));
        using (client)
        {
            var error = await Assert.ThrowsAsync<CorfedoClientException>(() => ReadAsync(client.Ai.Stream(Ask)));
            Assert.Equal((CorfedoFailure.AccessDenied, "permission_denied"), (error.Failure, error.ServerCode));
            Assert.DoesNotContain("secret", error.Message);
        }

        var handler = new ScriptedHandler((_, _) => Task.FromResult(Stream(Started + Delta(1, 1, new string('x', 2048)))()));
        using var bounded = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new() { MaximumResponseBytes = 1024 }, handler);
        var large = await Assert.ThrowsAsync<CorfedoClientException>(() => ReadAsync(bounded.Ai.Stream(Ask)));
        Assert.Equal(CorfedoFailure.ResponseTooLarge, large.Failure);

        (client, _) = Client(Stream(Event("text.delta", """{"type":"text.delta","sequence":"1","step":1,"text":"x"}""", 1)));
        using (client)
            Assert.Equal(CorfedoFailure.ProtocolIncompatible, (await Assert.ThrowsAsync<CorfedoClientException>(() => ReadAsync(client.Ai.Stream(Ask)))).Failure);
    }

    [Fact]
    public async Task Start_refusals_keep_their_code_scope_and_spending_limit()
    {
        var (client, requests) = Client(
            Failure(HttpStatusCode.Forbidden, "missing_scope", ""","scope":"corfedo:ai:invoke" """),
            Failure(HttpStatusCode.Conflict, "conversation_busy"),
            Failure(HttpStatusCode.Conflict, "limit_exceeded", ""","limit":{"scope":"tenant","resetsAt":"2026-11-01T00:00:00Z"}"""));
        using (client)
        {
            var scope = await Assert.ThrowsAsync<CorfedoClientException>(() => ReadAsync(client.Ai.Stream(Ask)));
            Assert.Equal((CorfedoFailure.AccessDenied, "missing_scope", "corfedo:ai:invoke"), (scope.Failure, scope.ServerCode, scope.Scope));
            var busy = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Ai.SendAsync(Ask));
            Assert.Equal((CorfedoFailure.Conflict, "conversation_busy"), (busy.Failure, busy.ServerCode));
            var limit = await Assert.ThrowsAsync<CorfedoClientException>(() => client.Ai.SendAsync(Ask));
            Assert.Equal((CorfedoFailure.SpendingLimitReached, ApiSpendingLimitScope.Tenant), (limit.Failure, limit.SpendingLimit!.Scope));
            Assert.Equal(3, requests.Count);
        }
    }

    [Fact]
    public async Task Waiting_calls_resend_a_lost_request_and_return_the_run_result()
    {
        var result = $$"""{"runId":"{{Run}}","conversationId":"{{Conversation}}","messageId":"{{Message}}","status":"waitingForClient","requiredCalls":[{"callId":"{{Call}}","name":"read_local","arguments":{},"deadline":"2026-10-27T12:00:00Z"}],"sequence":"6"}""";
        var (client, requests) = Client(Failure(HttpStatusCode.ServiceUnavailable, "unavailable"), Json(result));
        using (client)
        {
            var waited = await client.Ai.SendAsync(Ask with { Stream = true });
            Assert.Equal((AiRunStatus.WaitingForClient, Call, 6UL), (waited.Status, Assert.Single(waited.RequiredCalls).CallId, waited.Sequence));
            Assert.Equal(requests[0].Body, requests[1].Body);
            Assert.DoesNotContain("stream", requests[1].Body);
            Assert.Equal("application/json", requests[1].Accept);
        }
    }

    [Fact]
    public async Task A_message_without_a_client_message_id_gets_one_per_call_that_its_resends_keep()
    {
        var result = $$"""{"runId":"{{Run}}","conversationId":"{{Conversation}}","messageId":"{{Message}}","status":"ended","outcome":"completed","answer":"a","requiredCalls":[],"sequence":"9"}""";
        var (client, requests) = Client(Stream("", drop: true), Stream(Started + Completed), Failure(HttpStatusCode.ServiceUnavailable, "unavailable"),
            Json(result));
        using (client)
        {
            var message = Ask with { ClientMessageId = null };
            await ReadAsync(client.Ai.Stream(message));
            await client.Ai.SendAsync(message);

            var ids = requests.Select(x => JsonDocument.Parse(x.Body).RootElement.GetProperty("clientMessageId").GetGuid()).ToList();
            Assert.Equal(7, ids[0].Version);
            Assert.Equal((ids[0], ids[2]), (ids[1], ids[3]));
            Assert.NotEqual(ids[0], ids[2]);
            Assert.Null(message.ClientMessageId);
        }
    }

    [Fact]
    public async Task Run_profile_and_conversation_operations_use_their_routes()
    {
        var conversation = $$"""{"conversationId":"{{Conversation}}","title":"t","createdAt":"2026-10-27T10:00:00Z","lastActivityAt":"2026-10-27T10:00:00Z","running":false,"messages":[]}""";
        var (client, requests) = Client(
            Json(Snapshot(6, "running", "[]").Split("data: ")[1].Trim()),
            Json("""{"outcome":"requested"}"""),
            Json($$"""{"profiles":[{"profileId":"{{Profile}}","name":"Default","description":"","model":"m","default":true,"usable":true}]}"""),
            Json("""{"conversations":[],"nextCursor":"n"}"""),
            Json(conversation),
            () => new HttpResponseMessage(HttpStatusCode.NoContent));
        using (client)
        {
            Assert.Equal(6UL, (await client.Ai.GetRunAsync(Run)).Sequence);
            Assert.Equal(AiCancelOutcome.Requested, (await client.Ai.CancelAsync(Run)).Outcome);
            Assert.True(Assert.Single((await client.Ai.ListProfilesAsync()).Profiles).Default);
            Assert.Equal("n", (await client.Ai.ListConversationsAsync(10, "a b")).NextCursor);
            Assert.Equal("t", (await client.Ai.GetConversationAsync(Conversation, 5, 9)).Title);
            await client.Ai.DeleteConversationAsync(Conversation);
            Assert.Equal([
                (HttpMethod.Get, $"/api/v1/ai/runs/{Run}"), (HttpMethod.Post, $"/api/v1/ai/runs/{Run}/cancel"), (HttpMethod.Get, "/api/v1/ai/profiles"),
                (HttpMethod.Get, "/api/v1/ai/conversations?limit=10&cursor=a%20b"), (HttpMethod.Get, $"/api/v1/ai/conversations/{Conversation}?limit=5&beforeOrdinal=9"),
                (HttpMethod.Delete, $"/api/v1/ai/conversations/{Conversation}")], requests.Select(x => (x.Method, x.Path)));
        }
    }

    [Fact]
    public async Task Requests_outside_the_server_bounds_are_rejected_before_sending()
    {
        var (client, requests) = Client();
        using (client)
        {
            var large = JsonDocument.Parse(JsonSerializer.Serialize(new string('x', 64 * 1024))).RootElement;
            Assert.Throws<CorfedoClientException>(() => client.Ai.StreamToolResults(Conversation, new() { Results = [new() { CallId = Call, Output = large }] }));
            Assert.Throws<CorfedoClientException>(() => client.Ai.StreamToolResults(Conversation, new() { Results = [new() { CallId = Call }] }));
            Assert.Throws<CorfedoClientException>(() => client.Ai.Stream(Ask with { Text = " " }));
            await Assert.ThrowsAsync<CorfedoClientException>(() => client.Ai.SendAsync(Ask with { ClientMessageId = Guid.Empty }));
            Assert.Empty(requests);
        }
    }

    [Fact]
    public void Sign_in_requests_code_and_dependency_read_and_security_and_AI_only_when_asked()
    {
        var options = new Authentication.HumanAuthenticationOptions { ApiBaseUri = Fixtures.Binding.ApiBaseUri };
        Assert.Equal(["corfedo:repositories:code:read", "corfedo:repositories:dependencies:read", "offline_access"], options.Scopes);
        (options with { Scopes = [.. options.Scopes, "corfedo:repositories:security:read", "corfedo:ai:invoke"] }).Validate();
        (options with { Scopes = ["corfedo:repositories:security:read", "offline_access"] }).Validate();
        foreach (var unknown in new[] { "corfedo:ai:admin", "corfedo:repositories:metadata:read" })
            Assert.Throws<ArgumentException>(() => (options with { Scopes = [.. options.Scopes, unknown] }).Validate());
    }
}
