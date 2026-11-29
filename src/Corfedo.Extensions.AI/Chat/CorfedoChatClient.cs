using System.Runtime.CompilerServices;
using System.Text.Json;
using Corfedo.Client;
using Corfedo.Client.Ai;
using Corfedo.Client.Models;
using Microsoft.Extensions.AI;

namespace Corfedo.Extensions.AI;

/// <summary>
/// Corfedo's agent as a stateful <see cref="IChatClient"/>: the conversation lives in Corfedo, so a call sends one new user message, or
/// the results of the client tool calls of a pending turn, to the conversation named by <see cref="ChatOptions.ConversationId"/>.
/// The profile set for API access answers, and responses name it as <see cref="ChatResponse.ModelId"/>; <see cref="ChatOptions.ModelId"/> is rejected. <see cref="ChatOptions.Tools"/>
/// functions become client tools the caller runs, for example with <c>UseFunctionInvocation</c>; Corfedo's own tool calls are reported
/// as informational <see cref="FunctionCallContent"/>. Sources, references, limits and core tools come from <see cref="CorfedoChatOptions"/>
/// returned by <see cref="ChatOptions.RawRepresentationFactory"/>. Unsupported input fails with <see cref="CorfedoUnsupportedInputException"/>.
/// </summary>
/// <remarks>
/// The answer comes from the run's completion. Streamed text is display output: it includes the text of steps that end with tool calls, and
/// if text already yielded is discarded the streaming call fails with <see cref="CorfedoOutputDiscardedException"/>. With an output schema
/// the streaming call yields the validated answer once. A response's <see cref="ChatResponse.ResponseId"/> is the run ID and its
/// <see cref="ChatResponse.RawRepresentation"/> of the response and of the final update the ended <see cref="AiRunStream"/>, which
/// carries the outcome, citations and usage. Cancelling a call
/// ends its subscription, not the run; <see cref="CancelRunAsync"/> cancels the run. The consumer owns the <see cref="CorfedoClient"/>.
/// </remarks>
public sealed class CorfedoChatClient(CorfedoClient client) : IChatClient
{
    private readonly CorfedoClient client = client ?? throw new ArgumentNullException(nameof(client));
    private static readonly ChatClientMetadata Metadata = new("corfedo");

    public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var request = ChatInput.Read(messages, options, this);
        var run = Open(request);
        List<AIContent> tools = [];
        await foreach (var item in run.WithCancellation(cancellationToken).ConfigureAwait(false))
            if (item is AiToolStartedEvent started) tools.Add(Informational(started));
        var conversation = run.ConversationId!.Value;
        List<ChatMessage> output = [];
        if (tools.Count > 0) output.Add(new(ChatRole.Assistant, tools) { MessageId = $"{run.RunId:D}:tools" });
        var response = new ChatResponse(output)
        {
            ConversationId = conversation.ToString("D"), ResponseId = run.RunId!.Value.ToString("D"), ModelId = run.ProfileId?.ToString("D")
        };
        if (run.Status == AiRunStatus.WaitingForClient)
        {
            output.Add(new(ChatRole.Assistant, [.. run.RequiredCalls.Select(Call)]) { MessageId = $"{run.RunId:D}:calls" });
            response.FinishReason = ChatFinishReason.ToolCalls;
            return response;
        }
        output.Add(new(ChatRole.Assistant, Answer(run)) { MessageId = $"{run.RunId:D}:answer" });
        (response.FinishReason, response.Usage, response.RawRepresentation) = (Finish(run.Outcome!.Value), Usage(run.Usage), run);
        return response;
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var request = ChatInput.Read(messages, options, this);
        var run = Open(request);
        var structured = request.Message?.OutputSchema is not null;
        // Text this call yielded per step, and, for a tool-result call, the steps earlier calls delivered.
        Dictionary<int, string> yielded = [];
        HashSet<int> delivered = [];
        var baseline = request.Results is not null;
        await foreach (var item in run.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            switch (item)
            {
                case AiTextDeltaEvent delta when !structured:
                    baseline = false;
                    yielded[delta.Step] = yielded.GetValueOrDefault(delta.Step, "") + delta.Text;
                    yield return Update(run, [new TextContent(delta.Text)], delta.Step);
                    break;
                case AiTextDiscardedEvent discarded:
                    if (yielded.Any(x => x.Key >= discarded.Step && x.Value.Length > 0)) throw Discarded(run);
                    foreach (var step in yielded.Keys.Where(x => x >= discarded.Step).ToArray()) yielded.Remove(step);
                    break;
                case AiRunSnapshotEvent snapshot:
                    // The first snapshot of a tool-result call holds the steps earlier calls delivered; their text is not yielded again.
                    if (baseline) delivered.UnionWith(snapshot.Steps.Where(x => x.Committed).Select(x => x.Step));
                    baseline = false;
                    var steps = snapshot.Steps.ToDictionary(x => x.Step, x => x.Text);
                    if (yielded.Any(x => x.Value.Length > 0 && !steps.GetValueOrDefault(x.Key, "").StartsWith(x.Value, StringComparison.Ordinal))) throw Discarded(run);
                    foreach (var (step, text) in steps.OrderBy(x => x.Key))
                    {
                        var known = yielded.GetValueOrDefault(step, "");
                        if (structured || delivered.Contains(step) || text.Length == known.Length) continue;
                        yielded[step] = text;
                        yield return Update(run, [new TextContent(text[known.Length..])], step);
                    }
                    break;
                case AiToolStartedEvent started:
                    baseline = false;
                    yield return Update(run, [Informational(started)], null);
                    break;
                case AiRunRequiresActionEvent:
                    var calls = Update(run, [.. run.RequiredCalls.Select(Call)], null);
                    calls.FinishReason = ChatFinishReason.ToolCalls;
                    yield return calls;
                    break;
            }
        }
        if (run.Status != AiRunStatus.Ended) yield break;
        var answer = Answer(run);
        if (structured) yield return Update(run, answer, null);
        var end = Update(run, run.Usage is null ? [] : [new UsageContent(Usage(run.Usage)!)], null);
        (end.FinishReason, end.RawRepresentation) = (Finish(run.Outcome!.Value), run);
        yield return end;
    }

    /// <summary>Requests cancellation of the run a response or update named by its <see cref="ChatResponse.ResponseId"/>.</summary>
    public Task<AiRunCancellation> CancelRunAsync(string responseId, CancellationToken cancellationToken = default) =>
        Guid.TryParseExact(responseId, "D", out var run) ? client.Ai.CancelAsync(run, cancellationToken)
            : throw new ArgumentException("A Corfedo response ID is a run ID.", nameof(responseId));

    public object? GetService(Type serviceType, object? serviceKey = null)
    {
        ArgumentNullException.ThrowIfNull(serviceType);
        if (serviceKey is not null) return null;
        if (serviceType == typeof(ChatClientMetadata)) return Metadata;
        return serviceType.IsInstanceOfType(this) ? this : serviceType.IsInstanceOfType(client) ? client : null;
    }

    public void Dispose() { }

    private AiRunStream Open(ChatInput request) => request.Results is { } results
        ? client.Ai.StreamToolResults(request.ConversationId!.Value, results)
        : client.Ai.Stream(request.Message!);

    private static ChatResponseUpdate Update(AiRunStream run, IList<AIContent> contents, int? step) => new(ChatRole.Assistant, contents)
    {
        ConversationId = run.ConversationId?.ToString("D"), ResponseId = run.RunId?.ToString("D"), ModelId = run.ProfileId?.ToString("D"),
        MessageId = step is { } number ? $"{run.RunId:D}:{number}" : $"{run.RunId:D}:answer"
    };

    // The answer of an ended run: Markdown text, or the JSON value of an output schema as its JSON text.
    private static List<AIContent> Answer(AiRunStream run)
    {
        if (run.Answer is not { ValueKind: not JsonValueKind.Null } answer)
            throw new CorfedoRunException(run.RunId!.Value, run.ConversationId!.Value, run.Outcome!.Value, run.FailureCategory);
        return [new TextContent(answer.ValueKind == JsonValueKind.String ? answer.GetString() : answer.GetRawText())];
    }

    private static CorfedoOutputDiscardedException Discarded(AiRunStream run) => new(run.RunId!.Value, run.ConversationId!.Value);

    private static FunctionCallContent Call(AiToolCall call) => new(call.CallId.ToString("D"), call.Name, Arguments(call.Arguments));

    private static FunctionCallContent Informational(AiToolStartedEvent started)
    {
        JsonElement? arguments = null;
        try
        {
            using var parsed = JsonDocument.Parse(started.Arguments);
            arguments = parsed.RootElement.Clone();
        }
        catch (JsonException) { }
        return new(started.CallId.ToString("D"), started.Name, arguments is { } value ? Arguments(value) : null) { InformationalOnly = true };
    }

    private static Dictionary<string, object?>? Arguments(JsonElement arguments) => arguments.ValueKind == JsonValueKind.Object
        ? arguments.EnumerateObject().ToDictionary(x => x.Name, x => (object?)x.Value.Clone())
        : null;

    private static ChatFinishReason Finish(Open<AiRunOutcome> outcome) => outcome == AiRunOutcome.CompletedTruncated ? ChatFinishReason.Length : ChatFinishReason.Stop;

    private static UsageDetails? Usage(AiUsage? usage) => usage is null ? null : new()
    {
        InputTokenCount = Count(usage.InputTokens), OutputTokenCount = Count(usage.OutputTokens), CachedInputTokenCount = Count(usage.CachedInputTokens),
        TotalTokenCount = Count(usage.InputTokens) + Count(usage.OutputTokens)
    };

    private static long Count(ulong value) => value > long.MaxValue ? long.MaxValue : (long)value;
}
