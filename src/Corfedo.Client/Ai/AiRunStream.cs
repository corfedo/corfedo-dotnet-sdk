using System.Diagnostics;
using System.Net.ServerSentEvents;
using System.Text.Json;
using Corfedo.Client.Http;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Ai;

/// <summary>
/// One logical call that follows an AI run: a message, a tool-result submission or a reattach. Enumerating it sends the request once and
/// yields the run's events until the run ends or waits for client tool results. A dropped connection, an idle stream or an expired
/// credential is recovered inside the call: a message whose <c>run.started</c> never arrived is sent again with the same client message
/// ID, and otherwise the call reattaches after the last sequence it received. A <c>run.snapshot</c> replaces the state the call holds.
/// Ending the enumeration ends the subscription, never the run.
/// </summary>
/// <remarks>
/// The properties hold the run's state as the events received so far state it. The answer comes from <c>run.completed</c> or a terminal
/// snapshot, never from streamed text, which is provisional. The client tool calls of a message or tool-result call are its own
/// (<see cref="RequiredCalls"/>), across reconnects; a reattach only observes open calls (<see cref="PendingCalls"/>).
/// </remarks>
public sealed class AiRunStream : IAsyncEnumerable<AiRunEvent>
{
    internal enum Origin { Message, ToolResults, Reattach }

    private readonly AiOperations ai;
    private readonly Origin origin;
    private readonly byte[]? body;
    private readonly Guid? toolResultsConversation;
    private readonly SortedDictionary<int, (string Text, bool Committed)> steps = [];
    private int enumerated;
    private CorfedoClientException? lastFailure;
    private long recoveringSince;

    internal AiRunStream(AiOperations ai, Origin origin, byte[]? body, Guid? conversation, Guid? run, ulong? after)
    {
        (this.ai, this.origin, this.body, toolResultsConversation, RunId, Sequence) = (ai, origin, body, conversation, run, after);
        ConversationId = conversation;
    }

    public Guid? RunId { get; private set; }
    public Guid? ConversationId { get; private set; }
    /// <summary>The user message of a message call.</summary>
    public Guid? MessageId { get; private set; }
    /// <summary>The profile a message call's run uses.</summary>
    public Guid? ProfileId { get; private set; }
    /// <summary>The last journal sequence received; a later reattach continues after it.</summary>
    public ulong? Sequence { get; private set; }
    public Open<AiRunStatus>? Status { get; private set; }
    public Open<AiRunOutcome>? Outcome { get; private set; }
    public string? FailureCategory { get; private set; }
    /// <summary>The answer of an ended run: Markdown text as a JSON string, or the JSON value of an output schema; null when the outcome
    /// has none.</summary>
    public JsonElement? Answer { get; private set; }
    public IReadOnlyDictionary<string, AiCitation>? Citations { get; private set; }
    public AiUsage? Usage { get; private set; }
    /// <summary>The client tool calls this call returns to its caller to run, when the run waits for them. Empty for a reattach.</summary>
    public IReadOnlyList<AiToolCall> RequiredCalls { get; private set; } = [];
    /// <summary>The client tool calls open as last reported, whoever runs them.</summary>
    public IReadOnlyList<AiToolCall> PendingCalls { get; private set; } = [];
    /// <summary>The per-call outcomes of a tool-result call.</summary>
    public IReadOnlyList<AiToolResultStatus>? ToolResultOutcomes { get; private set; }

    /// <summary>The provisional text of the root agent's steps as the events received so far state it.</summary>
    public IReadOnlyList<AiStepText> Steps => [.. steps.Select(x => new AiStepText { Step = x.Key, Text = x.Value.Text, Committed = x.Value.Committed })];

    public async IAsyncEnumerator<AiRunEvent> GetAsyncEnumerator(CancellationToken cancellationToken = default)
    {
        if (Interlocked.Exchange(ref enumerated, 1) != 0) throw new InvalidOperationException("An AI run stream is enumerated once.");
        var failures = 0;
        while (true)
        {
            var (operation, opened) = await OpenAsync(cancellationToken).ConfigureAwait(false);
            if (opened is null)
            {
                await RetryAsync(++failures, null, operation, cancellationToken).ConfigureAwait(false);
                continue;
            }
            CorfedoClientException? dropped = null;
            using (opened)
            {
                var content = await opened.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                await using var events = new EventStreamBody(content, ai.MaximumEventBytes, ai.IdleTimeout, operation);
                await using var items = SseParser.Create(events, (type, data) => Parse(type, data, operation)).EnumerateAsync(cancellationToken)
                    .GetAsyncEnumerator(cancellationToken);
                while (true)
                {
                    try
                    {
                        if (!await items.MoveNextAsync().ConfigureAwait(false)) break;
                    }
                    catch (CorfedoClientException failure) when (failure.Failure == CorfedoFailure.TransportFailure)
                    {
                        dropped = failure;
                        break;
                    }
                    catch (Exception failure) when (failure is HttpRequestException or IOException)
                    {
                        dropped = new(CorfedoFailure.TransportFailure, operation);
                        break;
                    }
                    if (items.Current.Data is not { } item) continue;
                    failures = 0;
                    if (item is AiRunErrorEvent error)
                    {
                        if (!error.Retryable) throw Failure(error, operation);
                        dropped = Failure(error, operation);
                        break;
                    }
                    if (!Apply(item, operation)) continue;
                    yield return item;
                    if (item is AiRunCompletedEvent or AiRunRequiresActionEvent or AiRunSnapshotEvent { Status.Known: AiRunStatus.Ended }) yield break;
                }
            }
            await RetryAsync(++failures, dropped, operation, cancellationToken).ConfigureAwait(false);
        }
    }

    // Opens the call's next connection: the request itself until it was answered, then a reattach to its run. A retryable failure to
    // open returns no response.
    private async Task<(string Operation, HttpResponseMessage? Response)> OpenAsync(CancellationToken ct)
    {
        var (method, path, operation, content) = (origin, RunId, ToolResultOutcomes) switch
        {
            (Origin.Message, null, _) => (HttpMethod.Post, "api/v1/ai/messages", "sendAiMessage", body),
            (Origin.ToolResults, _, null) => (HttpMethod.Post, $"api/v1/ai/conversations/{toolResultsConversation:D}/tool-results", "submitAiToolResults", body),
            (_, { } run, _) => (HttpMethod.Get, $"api/v1/ai/runs/{run:D}/events" + (Sequence is { } after ? $"?after={after}" : ""), "streamAiRunEvents", null),
            _ => throw new InvalidOperationException("A tool-result call knows its run after its outcomes.")
        };
        try { return (operation, await ai.Transport.OpenEventsAsync(method, path, operation, content, ct).ConfigureAwait(false)); }
        catch (CorfedoClientException failure) when (AiOperations.Retryable(failure))
        {
            lastFailure = failure;
            return (operation, null);
        }
    }

    private async Task RetryAsync(int failures, CorfedoClientException? dropped, string operation, CancellationToken ct)
    {
        var failure = dropped ?? lastFailure ?? new CorfedoClientException(CorfedoFailure.TransportFailure, operation);
        lastFailure = null;
        if (failures == 1) recoveringSince = Stopwatch.GetTimestamp();
        if (!await ai.BackOffAsync(failure, failures, recoveringSince, ct).ConfigureAwait(false)) throw failure;
    }

    // Applies an event to the call's state; false for an event already received on an earlier connection.
    private bool Apply(AiRunEvent item, string operation)
    {
        if (RunId is null && item is not (AiRunStartedEvent or AiToolResultsOutcomesEvent))
            throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation);
        if (item is AiTextDeltaEvent or AiTextDiscardedEvent or AiStepCompletedEvent or AiToolStartedEvent or AiToolCompletedEvent
            or AiToolRequestedEvent or AiRunStatusEvent && Sequenced(item) <= Sequence) return false;
        switch (item)
        {
            case AiRunStartedEvent started:
                Same(started.RunId, operation);
                (ConversationId, MessageId, ProfileId) = (started.ConversationId, started.MessageId, started.ProfileId);
                break;
            case AiToolResultsOutcomesEvent outcomes:
                Same(outcomes.RunId, operation);
                ToolResultOutcomes = outcomes.Outcomes;
                break;
            case AiRunSnapshotEvent snapshot:
                Same(snapshot.RunId, operation);
                (Sequence, Status, PendingCalls) = (snapshot.Sequence, snapshot.Status, snapshot.PendingCalls);
                steps.Clear();
                foreach (var step in snapshot.Steps) steps[step.Step] = (step.Text, step.Committed);
                if (snapshot.Status == AiRunStatus.Ended)
                    End(snapshot.Outcome ?? throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation),
                        snapshot.FailureCategory, snapshot.Answer, snapshot.Citations, snapshot.Usage);
                break;
            case AiRunStatusEvent status:
                (Sequence, Status) = (status.Sequence, status.Status);
                break;
            case AiTextDeltaEvent delta:
                Sequence = delta.Sequence;
                steps[delta.Step] = (steps.TryGetValue(delta.Step, out var text) ? text.Text + delta.Text : delta.Text, false);
                break;
            case AiTextDiscardedEvent discarded:
                Sequence = discarded.Sequence;
                foreach (var step in steps.Keys.Where(x => x >= discarded.Step).ToArray()) steps.Remove(step);
                break;
            case AiStepCompletedEvent completed:
                Sequence = completed.Sequence;
                if (steps.TryGetValue(completed.Step, out var done)) steps[completed.Step] = (done.Text, true);
                break;
            case AiRunRequiresActionEvent action:
                (Sequence, Status, PendingCalls) = (action.Sequence, (Open<AiRunStatus>)AiRunStatus.WaitingForClient, action.Calls);
                if (origin != Origin.Reattach) RequiredCalls = action.Calls;
                break;
            case AiRunCompletedEvent ended:
                Sequence = ended.Sequence;
                End(ended.Outcome, ended.FailureCategory, ended.Answer, ended.Citations, ended.Usage);
                break;
            default:
                Sequence = Sequenced(item);
                break;
        }
        return true;
    }

    private void Same(Guid run, string operation)
    {
        if (RunId is { } known && known != run) throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation);
        RunId = run;
    }

    private void End(Open<AiRunOutcome> outcome, string? failureCategory, JsonElement? answer, IReadOnlyDictionary<string, AiCitation>? citations,
        AiUsage? usage)
    {
        (Status, Outcome, FailureCategory, Answer, Citations, Usage, PendingCalls) = ((Open<AiRunStatus>)AiRunStatus.Ended, outcome, failureCategory, answer, citations, usage, []);
    }

    private static ulong? Sequenced(AiRunEvent item) => item switch
    {
        AiTextDeltaEvent x => x.Sequence, AiTextDiscardedEvent x => x.Sequence, AiStepCompletedEvent x => x.Sequence,
        AiToolStartedEvent x => x.Sequence, AiToolCompletedEvent x => x.Sequence, AiToolRequestedEvent x => x.Sequence,
        AiRunStatusEvent x => x.Sequence, _ => null
    };

    // An event whose name is unknown is skipped; a known event must be valid and carry its name as its type.
    private static AiRunEvent? Parse(string type, ReadOnlySpan<byte> data, string operation)
    {
        if (!AiOperations.EventNames.Contains(type)) return null;
        try
        {
            var item = JsonSerializer.Deserialize(data, CorfedoJson.Context.AiRunEvent);
            if (item is not null && AiOperations.EventName(item) == type) return item;
        }
        catch (JsonException) { }
        throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation);
    }

    // Only the stream's public codes are exposed; its message text is never diagnostic output.
    private static CorfedoClientException Failure(AiRunErrorEvent error, string operation) => error.Code switch
    {
        "permission_denied" => new(CorfedoFailure.AccessDenied, operation, serverCode: error.Code),
        "not_found" => new(CorfedoFailure.ReferenceUnavailable, operation, serverCode: error.Code),
        "credential_expired" or "unavailable" or "internal" => new(CorfedoFailure.StreamFailed, operation, serverCode: error.Code),
        _ => new(CorfedoFailure.StreamFailed, operation)
    };
}
