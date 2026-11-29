using System.Net;
using Corfedo.Client.Models;

namespace Corfedo.Client;

public enum CorfedoFailure
{
    AuthenticationRequired, ReauthorizationRequired, ConnectionMismatch, AccessDenied,
    InvalidRequest, ReferenceUnavailable, ContinuationInvalid, ContinuationExpired,
    RateLimited, ServiceUnavailable, TransportFailure, DeadlineExceeded,
    ProtocolIncompatible, ResponseTooLarge, RequestTooLarge, PaginationLimitReached,
    CredentialStoreUnavailable, CredentialPersistenceUncertain, RevocationUnconfirmed,
    /// <summary>The request conflicts with the conversation's or the workspace's current state; <see cref="CorfedoClientException.ServerCode"/>
    /// names it: <c>conversation_busy</c>, <c>client_message_conflict</c>, <c>other_source</c> or <c>profile_unavailable</c>.</summary>
    Conflict,
    /// <summary>A monthly AI spending limit is reached; <see cref="CorfedoClientException.SpendingLimit"/> says which and when it resets.</summary>
    SpendingLimitReached,
    /// <summary>An AI run's stream failed; <see cref="CorfedoClientException.ServerCode"/> carries the stream's error code.</summary>
    StreamFailed
}

public sealed class CorfedoClientException : Exception
{
    public CorfedoFailure Failure { get; }
    public string OperationId { get; }
    public HttpStatusCode? StatusCode { get; }
    public string? ServerCode { get; }
    public Guid? CorrelationId { get; }
    public TimeSpan? RetryAfter { get; }
    /// <summary>
    /// For <c>ambiguous_repository</c>, the authorized canonical repository names the request may refer to; for
    /// <c>repository_not_found</c>, readable repository names that contain the requested name's last segment, possibly none.
    /// </summary>
    public IReadOnlyList<string>? Candidates { get; }
    /// <summary>For <c>missing_scope</c>, the scope the credential lacks: sign in again with it, or use an API key that has it.</summary>
    public string? Scope { get; }
    /// <summary>For <see cref="CorfedoFailure.SpendingLimitReached"/>, the limit that is reached and when it resets.</summary>
    public ApiSpendingLimit? SpendingLimit { get; }

    internal CorfedoClientException(CorfedoFailure failure, string operationId,
        HttpStatusCode? statusCode = null, string? serverCode = null, Guid? correlationId = null, TimeSpan? retryAfter = null,
        IReadOnlyList<string>? candidates = null, string? scope = null, ApiSpendingLimit? spendingLimit = null, Exception? inner = null)
        : base($"Corfedo operation failed: {failure}.", inner)
    {
        Failure = failure;
        OperationId = operationId;
        StatusCode = statusCode;
        ServerCode = serverCode;
        CorrelationId = correlationId;
        RetryAfter = retryAfter;
        Candidates = candidates;
        Scope = scope;
        SpendingLimit = spendingLimit;
    }
}
