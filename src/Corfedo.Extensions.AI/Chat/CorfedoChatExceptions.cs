using Corfedo.Client.Models;

namespace Corfedo.Extensions.AI;

/// <summary>Code <c>unsupported_input</c>: the call carries input <see cref="CorfedoChatClient"/> cannot send to Corfedo. Nothing was sent.</summary>
public sealed class CorfedoUnsupportedInputException : NotSupportedException
{
    public string Code => "unsupported_input";
    /// <summary>The input that is not supported, such as <c>ChatOptions.Temperature</c> or <c>system message</c>.</summary>
    public string Input { get; }

    internal CorfedoUnsupportedInputException(string input, string reason) : base($"unsupported_input: {input}: {reason}") => Input = input;
}

/// <summary>Text the streaming call already yielded was discarded by the run, for example after a crash before its step committed. The
/// run continues; its answer can be read with the run ID.</summary>
public sealed class CorfedoOutputDiscardedException : Exception
{
    public Guid RunId { get; }
    public Guid ConversationId { get; }

    internal CorfedoOutputDiscardedException(Guid runId, Guid conversationId)
        : base($"Text already yielded for run {runId:D} was discarded; the run continues and its answer can be read.") =>
        (RunId, ConversationId) = (runId, conversationId);
}

/// <summary>The run ended without an answer: its outcome is a failure, a limit, an invalid structured answer or a cancellation.</summary>
public sealed class CorfedoRunException : Exception
{
    public Guid RunId { get; }
    public Guid ConversationId { get; }
    public Open<AiRunOutcome> Outcome { get; }
    public string? FailureCategory { get; }

    internal CorfedoRunException(Guid runId, Guid conversationId, Open<AiRunOutcome> outcome, string? failureCategory)
        : base($"Run {runId:D} ended {outcome} without an answer" + (failureCategory is null ? "." : $" ({failureCategory}).")) =>
        (RunId, ConversationId, Outcome, FailureCategory) = (runId, conversationId, outcome, failureCategory);
}
