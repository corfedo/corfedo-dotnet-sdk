using Corfedo.Client;

namespace Corfedo.Extensions.AI;

/// <summary>Safe tool failure; contains no arguments, credentials, raw HTTP body or inner exception.</summary>
public sealed class CorfedoAIToolException : Exception
{
    public string Code { get; }
    public Guid? CorrelationId { get; }
    public TimeSpan? RetryAfter { get; }
    /// <summary>
    /// For <c>ambiguous_repository</c>, the authorized canonical repository names the repo argument may refer to; for
    /// <c>repository_not_found</c>, readable repository names that contain its last segment, possibly none.
    /// </summary>
    public IReadOnlyList<string>? Candidates { get; }

    internal CorfedoAIToolException(string code, string guidance, Guid? correlationId = null, TimeSpan? retryAfter = null,
        IReadOnlyList<string>? candidates = null)
        : base($"{code}: {guidance}" + (candidates is { Count: > 0 } ? $" Candidates: {string.Join(", ", candidates)}." : "")
            + (correlationId is { } id ? $" Correlation: {id:D}." : "")
            + (retryAfter is { } delay ? $" Retry after {delay.TotalSeconds} seconds." : ""))
    { Code = code; CorrelationId = correlationId; RetryAfter = retryAfter; Candidates = candidates; }

    internal static CorfedoAIToolException From(CorfedoClientException error) => new(
        error.ServerCode ?? error.Failure.ToString(), error.ServerCode switch
        {
            "repository_not_found" => error.Candidates is { Count: > 0 }
                ? "No repository with this name is available; use one of the candidate names if it is the intended repository, or a name from list_repositories or a search result."
                : "No repository with this name is available; use a name from list_repositories or a search result.",
            "ambiguous_repository" => "Several repositories have this name; use one of the canonical names.",
            _ => Guidance(error.Failure)
        }, error.CorrelationId, error.RetryAfter, error.Candidates);

    private static string Guidance(CorfedoFailure failure) => failure switch
    {
        CorfedoFailure.AuthenticationRequired or CorfedoFailure.ReauthorizationRequired or CorfedoFailure.ConnectionMismatch =>
            "The consumer must reopen a verified client with valid credentials.",
        CorfedoFailure.AccessDenied => "The requested scope is not authorized.",
        CorfedoFailure.ContinuationExpired or CorfedoFailure.ContinuationInvalid => "Restart the traversal; repeat identical arguments when continuing.",
        CorfedoFailure.ReferenceUnavailable => "The addressed resource is unavailable; use a repo and path returned by a current search or listing.",
        CorfedoFailure.InvalidRequest => "Check the tool arguments and their documented bounds.",
        CorfedoFailure.RateLimited => "Retry only after the indicated delay.",
        _ => "The read did not complete. The consumer may retry or investigate using the correlation ID."
    };
}
