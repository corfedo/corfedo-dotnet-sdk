using Corfedo.Client.Models;
using Microsoft.Extensions.AI;

namespace Corfedo.Extensions.AI;

/// <summary>
/// Message inputs <see cref="ChatOptions"/> has no property for. Return an instance from <see cref="ChatOptions.RawRepresentationFactory"/>;
/// <see cref="CorfedoChatClient"/> applies it to a call that sends a user message. A call that sends tool results continues a run whose
/// inputs are fixed, so the factory is not invoked there.
/// </summary>
public sealed record CorfedoChatOptions
{
    /// <summary>The repositories and saved contexts the run reads; absent reads every authorized repository.</summary>
    public AiSources? Sources { get; init; }
    /// <summary>What the message is about: repositories, files (optionally lines) or directories.</summary>
    public IReadOnlyList<AiReference>? References { get; init; }
    /// <summary>Limits lowering the profile's.</summary>
    public AiRunLimits? Limits { get; init; }
    /// <summary>The core tools the run may use; absent allows the profile's tools.</summary>
    public IReadOnlyList<string>? Tools { get; init; }
}
