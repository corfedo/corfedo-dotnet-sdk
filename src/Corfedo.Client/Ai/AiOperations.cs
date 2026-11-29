using System.Diagnostics;
using System.Globalization;
using Corfedo.Client.Http;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Ai;

/// <summary>
/// Corfedo's agent: messages, client tool results, runs, profiles and API conversations. Requires the <c>corfedo:ai:invoke</c> scope;
/// sending a message also requires the repository read scopes its tools use. A credential without them fails with
/// <see cref="CorfedoFailure.AccessDenied"/>, server code <c>missing_scope</c> and the missing <see cref="CorfedoClientException.Scope"/>.
/// </summary>
public sealed class AiOperations
{
    // The server's request bounds: a message of up to 100,000 characters with client tools and an output schema; up to 64 client tool
    // results of at most 64 KiB each.
    internal const int MaximumMessageBytes = 1024 * 1024;
    internal const int MaximumToolResults = 64;
    internal const int MaximumToolResultBytes = 64 * 1024;
    private const int MaximumToolResultsBytes = MaximumToolResults * (MaximumToolResultBytes + 1024) + 4096;

    internal static readonly HashSet<string> EventNames =
    [
        "run.started", "run.snapshot", "run.status", "text.delta", "text.discarded", "step.completed", "tool.started", "tool.completed",
        "tool.requested", "run.requires_action", "tool_results.outcomes", "run.completed", "error"
    ];

    internal ApiTransport Transport { get; }
    internal int MaximumEventBytes { get; }
    // Twice the contract's 15-second maximum between heartbeats.
    internal TimeSpan IdleTimeout { get; set; } = TimeSpan.FromSeconds(30);
    internal Func<int, TimeSpan> RetryDelay { get; set; } = failures => TimeSpan.FromMilliseconds(Math.Min(8000, 250 << failures));
    /// <summary>How long recovery inside one call keeps retrying after its first consecutive failure; the stream idle timeout.</summary>
    internal TimeSpan RecoveryBudget { get; set; } = TimeSpan.FromSeconds(30);

    internal AiOperations(ApiTransport transport, CorfedoClientOptions options) => (Transport, MaximumEventBytes) = (transport, options.MaximumResponseBytes);

    /// <summary>Sends a message and waits until its run ends or waits for client tool results, at most until the credential's admitted
    /// lifetime ends; a result with status <c>running</c> is then reattached with <see cref="Reattach"/> after its sequence. A lost
    /// response is recovered by sending the same message again: its client message ID returns the existing run.</summary>
    /// <remarks>A message without a client message ID gets a new one for this call, so calling again sends a new message. Set the ID to
    /// repeat a message across calls or processes.</remarks>
    public async Task<AiRunResult> SendAsync(SendAiMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var body = ApiTransport.Serialize(Identified(message) with { Stream = null }, CorfedoJson.Context.SendAiMessage, ModelValidation.Validate,
            MaximumMessageBytes, "sendAiMessage");
        return await WaitAsync("api/v1/ai/messages", "sendAiMessage", body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a message and streams its run; see <see cref="AiRunStream"/>. The request is sent when enumeration starts. A message
    /// without a client message ID gets a new one, as with <see cref="SendAsync"/>.</summary>
    public AiRunStream Stream(SendAiMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        return new(this, AiRunStream.Origin.Message, ApiTransport.Serialize(Identified(message) with { Stream = true }, CorfedoJson.Context.SendAiMessage,
            ModelValidation.Validate, MaximumMessageBytes, "sendAiMessage"), null, null, null);
    }

    /// <summary>Submits results of client tool calls of one run of the conversation and waits for its continuation, as
    /// <see cref="SendAsync"/> does. A resubmission of identical results after a lost response reports them <c>alreadyResolved</c>.</summary>
    public async Task<AiRunResult> SubmitToolResultsAsync(Guid conversationId, SubmitAiToolResults results, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(results);
        var body = ApiTransport.Serialize(results with { Stream = null }, CorfedoJson.Context.SubmitAiToolResults, ModelValidation.Validate,
            MaximumToolResultsBytes, "submitAiToolResults");
        return await WaitAsync(ToolResultsPath(conversationId), "submitAiToolResults", body, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Submits client tool results and streams the run's continuation, starting with the per-call outcomes. Without
    /// <see cref="SubmitAiToolResults.After"/> the continuation starts with a <c>run.snapshot</c>.</summary>
    public AiRunStream StreamToolResults(Guid conversationId, SubmitAiToolResults results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var body = ApiTransport.Serialize(results with { Stream = true }, CorfedoJson.Context.SubmitAiToolResults, ModelValidation.Validate,
            MaximumToolResultsBytes, "submitAiToolResults");
        return new(this, AiRunStream.Origin.ToolResults, body, Id(conversationId), null, results.After);
    }

    /// <summary>Follows a run as an observer: from after the given sequence while the server still holds those events, otherwise and
    /// without it from a <c>run.snapshot</c>. Calls the run waits for are reported in <see cref="AiRunStream.PendingCalls"/>, not as
    /// the stream's own calls.</summary>
    public AiRunStream Reattach(Guid runId, ulong? after = null) => new(this, AiRunStream.Origin.Reattach, null, null, Id(runId), after);

    /// <summary>The run's current state as one snapshot, including the calls it waits for.</summary>
    public Task<AiRunSnapshotEvent> GetRunAsync(Guid runId, CancellationToken cancellationToken = default) =>
        Transport.GetAsync($"api/v1/ai/runs/{Id(runId):D}", "getAiRun", CorfedoJson.Context.AiRunSnapshotEvent, ModelValidation.Validate, cancellationToken);

    /// <summary>Requests cancellation of the run.</summary>
    public Task<AiRunCancellation> CancelAsync(Guid runId, CancellationToken cancellationToken = default) =>
        Transport.SendAsync(HttpMethod.Post, $"api/v1/ai/runs/{Id(runId):D}/cancel", "cancelAiRun", null, CorfedoJson.Context.AiRunCancellation,
            ModelValidation.Validate, false, cancellationToken);

    /// <summary>The profile set for API access, which answers every message, marked as the default; empty while Corfedo AI is off for the API.</summary>
    public Task<AiProfileList> ListProfilesAsync(CancellationToken cancellationToken = default) =>
        Transport.GetAsync("api/v1/ai/profiles", "listAiProfiles", CorfedoJson.Context.AiProfileList, ModelValidation.Validate, cancellationToken);

    /// <summary>The conversations the caller started through the API, most recently active first.</summary>
    public Task<AiConversationPage> ListConversationsAsync(int limit = 50, string? cursor = null, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 100 || cursor is { Length: 0 }) throw new CorfedoClientException(CorfedoFailure.InvalidRequest, "listAiConversations");
        var path = "api/v1/ai/conversations?limit=" + limit.ToString(CultureInfo.InvariantCulture);
        if (cursor is not null) path += "&cursor=" + Uri.EscapeDataString(cursor);
        return Transport.GetAsync(path, "listAiConversations", CorfedoJson.Context.AiConversationPage, ModelValidation.Validate, cancellationToken);
    }

    /// <summary>A conversation's latest messages with their runs, answers and citation maps; earlier messages are read with
    /// <see cref="AiConversation.EarlierBeforeOrdinal"/>.</summary>
    public Task<AiConversation> GetConversationAsync(Guid conversationId, int limit = 20, int? beforeOrdinal = null,
        CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 50 || beforeOrdinal < 2) throw new CorfedoClientException(CorfedoFailure.InvalidRequest, "getAiConversation");
        var path = $"api/v1/ai/conversations/{Id(conversationId):D}?limit=" + limit.ToString(CultureInfo.InvariantCulture);
        if (beforeOrdinal is { } before) path += "&beforeOrdinal=" + before.ToString(CultureInfo.InvariantCulture);
        return Transport.GetAsync(path, "getAiConversation", CorfedoJson.Context.AiConversation, ModelValidation.Validate, cancellationToken);
    }

    public Task DeleteConversationAsync(Guid conversationId, CancellationToken cancellationToken = default) =>
        Transport.DeleteAsync($"api/v1/ai/conversations/{Id(conversationId):D}", "deleteAiConversation", cancellationToken);

    // A request whose response was lost is sent again; the client message ID or the call IDs make the repeat return the same run.
    private async Task<AiRunResult> WaitAsync(string path, string operation, byte[] body, CancellationToken ct)
    {
        var since = 0L;
        for (var failures = 1; ; failures++)
        {
            try { return await Transport.PostAndWaitAsync(path, operation, body, CorfedoJson.Context.AiRunResult, ModelValidation.Validate, ct).ConfigureAwait(false); }
            catch (CorfedoClientException failure) when (Retryable(failure))
            {
                if (failures == 1) since = Stopwatch.GetTimestamp();
                if (!await BackOffAsync(failure, failures, since, ct).ConfigureAwait(false)) throw;
            }
        }
    }

    // Waits before the next attempt of a recovery whose first failure was at the given timestamp; false once the recovery budget is
    // spent or the server asks to wait beyond it.
    internal async Task<bool> BackOffAsync(CorfedoClientException failure, int failures, long since, CancellationToken ct)
    {
        var remaining = RecoveryBudget - Stopwatch.GetElapsedTime(since);
        if (remaining <= TimeSpan.Zero) return false;
        var delay = failure.RetryAfter ?? TimeSpan.FromTicks(Math.Min(RetryDelay(failures).Ticks, remaining.Ticks));
        if (delay > remaining) return false;
        await Task.Delay(delay, ct).ConfigureAwait(false);
        return true;
    }

    private static SendAiMessage Identified(SendAiMessage message) =>
        message.ClientMessageId is null ? message with { ClientMessageId = Guid.CreateVersion7() } : message;

    internal static bool Retryable(CorfedoClientException failure) => failure.Failure is CorfedoFailure.TransportFailure
        or CorfedoFailure.ServiceUnavailable or CorfedoFailure.DeadlineExceeded or CorfedoFailure.RateLimited;

    private static string ToolResultsPath(Guid conversationId) => $"api/v1/ai/conversations/{Id(conversationId):D}/tool-results";

    private static Guid Id(Guid id) => id != Guid.Empty ? id : throw new ArgumentException("An ID is required.", nameof(id));

    internal static string EventName(AiRunEvent item) => item switch
    {
        AiRunStartedEvent => "run.started", AiRunSnapshotEvent => "run.snapshot", AiRunStatusEvent => "run.status", AiTextDeltaEvent => "text.delta",
        AiTextDiscardedEvent => "text.discarded", AiStepCompletedEvent => "step.completed", AiToolStartedEvent => "tool.started",
        AiToolCompletedEvent => "tool.completed", AiToolRequestedEvent => "tool.requested", AiRunRequiresActionEvent => "run.requires_action",
        AiToolResultsOutcomesEvent => "tool_results.outcomes", AiRunCompletedEvent => "run.completed", AiRunErrorEvent => "error",
        _ => throw new ArgumentOutOfRangeException(nameof(item))
    };
}
