using System.Text.Json;
using Corfedo.Client.Models;
using Microsoft.Extensions.AI;

namespace Corfedo.Extensions.AI;

/// <summary>
/// What one chat call sends: a new user message, or the results of client tool calls of the conversation. Corfedo keeps the history and
/// owns sampling, so other messages, content and options are rejected rather than dropped. Message inputs without a ChatOptions
/// property come from <see cref="CorfedoChatOptions"/>.
/// </summary>
internal sealed record ChatInput(Guid? ConversationId, SendAiMessage? Message, SubmitAiToolResults? Results)
{
    internal static ChatInput Read(IEnumerable<ChatMessage> messages, ChatOptions? options, IChatClient client)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var list = messages.ToList();
        var conversation = Conversation(options);
        CheckOptions(options);
        if (list.Any(x => x is null)) throw Unsupported("messages", "Messages cannot be null.");
        if (list.SelectMany(x => x.Contents).OfType<FunctionResultContent>().Any())
        {
            if (conversation is null) throw Unsupported("FunctionResultContent", "Tool results continue a conversation; set ChatOptions.ConversationId.");
            if (list.Any(x => x.Contents.Any(y => y is not FunctionResultContent)))
                throw Unsupported("messages", "A call carries either one user message or tool results, not both.");
            return new(conversation, null, new() { Results = [.. list.SelectMany(x => x.Contents).Cast<FunctionResultContent>().Select(Result)] });
        }
        if (list.Count != 1) throw Unsupported("messages", "Corfedo keeps the history; send only the new user message.");
        var message = list[0];
        if (message.Role != ChatRole.User) throw Unsupported($"{message.Role} message", "Only a user message can be sent.");
        if (message.Contents.Count == 0 || message.Contents.Any(x => x is not TextContent))
            throw Unsupported("message content", "A user message is text.");
        var corfedo = Corfedo(options, client);
        return new(conversation, new()
        {
            ConversationId = conversation, ClientMessageId = Guid.CreateVersion7(), Text = message.Text,
            Sources = corfedo?.Sources, References = corfedo?.References, Limits = corfedo?.Limits, Tools = corfedo?.Tools,
            ClientTools = options?.Tools is { Count: > 0 } tools ? [.. tools.Select(Tool)] : null, OutputSchema = Schema(options)
        }, null);
    }

    private static Guid? Conversation(ChatOptions? options) => options?.ConversationId switch
    {
        null => null,
        var id when Guid.TryParseExact(id, "D", out var parsed) && parsed != Guid.Empty => parsed,
        _ => throw Unsupported("ChatOptions.ConversationId", "A Corfedo conversation ID is required.")
    };

    // Sampling and generation settings belong to the profile, and the profile set for API access answers.
    private static void CheckOptions(ChatOptions? options)
    {
        if (options is null) return;
        if (options.ModelId is not null)
            throw Unsupported("ChatOptions.ModelId", "The profile an administrator set for API access answers; responses name it as ModelId.");
        var set = new (string Name, bool Set)[]
        {
            ("Instructions", options.Instructions is not null), ("Temperature", options.Temperature is not null), ("TopP", options.TopP is not null),
            ("TopK", options.TopK is not null), ("FrequencyPenalty", options.FrequencyPenalty is not null),
            ("PresencePenalty", options.PresencePenalty is not null), ("Seed", options.Seed is not null),
            ("MaxOutputTokens", options.MaxOutputTokens is not null), ("StopSequences", options.StopSequences is { Count: > 0 }),
            ("Reasoning", options.Reasoning is not null), ("ToolMode", options.ToolMode is not (null or AutoChatToolMode)),
            ("AllowMultipleToolCalls", options.AllowMultipleToolCalls is false), ("AllowBackgroundResponses", options.AllowBackgroundResponses is true),
            ("ContinuationToken", options.ContinuationToken is not null), ("AdditionalProperties", options.AdditionalProperties is { Count: > 0 })
        }.FirstOrDefault(x => x.Set);
        if (set.Name is { } name) throw Unsupported($"ChatOptions.{name}", "Generation settings are the profile's.");
    }

    private static CorfedoChatOptions? Corfedo(ChatOptions? options, IChatClient client) => options?.RawRepresentationFactory?.Invoke(client) switch
    {
        null => null,
        CorfedoChatOptions corfedo => corfedo,
        _ => throw Unsupported("ChatOptions.RawRepresentationFactory", "The factory returns CorfedoChatOptions.")
    };

    private static AiClientTool Tool(AITool tool) => tool is AIFunctionDeclaration function
        ? new() { Name = function.Name, Description = function.Description, Parameters = function.JsonSchema }
        : throw Unsupported($"tool {tool.Name}", "Only functions the caller runs can be declared.");

    private static JsonElement? Schema(ChatOptions? options) => options?.ResponseFormat switch
    {
        null or ChatResponseFormatText => null,
        ChatResponseFormatJson { Schema: { } schema } => schema,
        _ => throw Unsupported("ChatOptions.ResponseFormat", "Structured answers need a JSON schema.")
    };

    // A failed function's result is the error the model receives.
    private static AiToolResult Result(FunctionResultContent result)
    {
        if (!Guid.TryParseExact(result.CallId, "D", out var call) || call == Guid.Empty)
            throw Unsupported("FunctionResultContent.CallId", "The call ID must come from a Corfedo tool call.");
        var value = Json(result.Result);
        return result.Exception is null ? new() { CallId = call, Output = value } : new() { CallId = call, Error = value };
    }

    private static JsonElement Json(object? value)
    {
        if (value is JsonElement element) return element;
        try
        {
            return value is null ? JsonElement.Parse("null") : JsonSerializer.SerializeToElement(value, AIJsonUtilities.DefaultOptions.GetTypeInfo(value.GetType()));
        }
        catch (Exception failure) when (failure is NotSupportedException or JsonException or InvalidOperationException)
        {
            throw Unsupported("FunctionResultContent.Result", "The result must be serializable as JSON.");
        }
    }

    private static CorfedoUnsupportedInputException Unsupported(string input, string reason) => new(input, reason);
}
