using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Corfedo.Client.Authentication;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Http;

internal sealed class ApiTransport : IDisposable
{
    private readonly HttpClient http;
    private readonly Uri apiBaseUri;
    private ConnectionBinding? binding;
    private readonly ICorfedoCredential credential;
    private readonly CorfedoClientOptions options;

    internal ApiTransport(Uri apiBaseUri, ICorfedoCredential credential, CorfedoClientOptions options,
        HttpMessageHandler? testingHandler = null)
    {
        ArgumentNullException.ThrowIfNull(apiBaseUri);
        ArgumentNullException.ThrowIfNull(credential);
        EndpointPolicy.ValidateBase(apiBaseUri);
        options.Validate();
        this.apiBaseUri = apiBaseUri;
        this.credential = credential;
        this.options = options;
        http = new HttpClient(testingHandler ?? EndpointPolicy.CreateHandler(), disposeHandler: testingHandler is null) { Timeout = Timeout.InfiniteTimeSpan };
    }

    internal Task<T> GetAsync<T>(string path, string operation, JsonTypeInfo<T> type,
        Action<T> validate, CancellationToken ct) => SendAsync(HttpMethod.Get, path, operation, null, type, validate, false, ct);

    internal Task<TResponse> PostAsync<TRequest, TResponse>(string path, string operation, TRequest request,
        JsonTypeInfo<TRequest> requestType, Action<TRequest> requestValidation,
        JsonTypeInfo<TResponse> responseType, Action<TResponse> responseValidation, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, path, operation, request, requestType, requestValidation, responseType, responseValidation, HttpStatusCode.OK, ct);

    /// <summary>Sends a JSON request and reads the JSON response of the operation's success status.</summary>
    internal async Task<TResponse> SendAsync<TRequest, TResponse>(HttpMethod method, string path, string operation, TRequest request,
        JsonTypeInfo<TRequest> requestType, Action<TRequest> requestValidation,
        JsonTypeInfo<TResponse> responseType, Action<TResponse> responseValidation, HttpStatusCode success, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var bytes = Serialize(request, requestType, requestValidation, options.MaximumRequestBytes, operation);
        return await SendAsync(method, path, operation, bytes, responseType, responseValidation, false, ct, success).ConfigureAwait(false);
    }

    /// <summary>Posts a JSON request for the operation's text form.</summary>
    internal Task<ApiText> PostTextAsync<TRequest>(string path, string operation, TRequest request, JsonTypeInfo<TRequest> requestType,
        Action<TRequest> requestValidation, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return SendTextAsync(HttpMethod.Post, path, operation, Serialize(request, requestType, requestValidation, options.MaximumRequestBytes, operation), ct);
    }

    /// <summary>Asks for the operation's text form: UTF-8 <c>text/plain</c>, with the coverage state the server sends with it. Failures stay
    /// typed, because the server answers them as JSON.</summary>
    internal async Task<ApiText> SendTextAsync(HttpMethod method, string path, string operation, byte[]? bytes, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.RequestTimeout);
        try
        {
            using var response = await OpenAsync(method, path, operation, bytes, "text/plain", null, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK
                || response.Content.Headers.ContentType?.CharSet is { } charset && !charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, response.StatusCode);
            var body = await BoundedBody.ReadAsync(response.Content, options.MaximumResponseBytes, operation, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            var coverage = response.Headers.TryGetValues(CoverageHeader, out var values) ? values.ToArray() : [];
            if (coverage.Length > 1) throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation);
            return new(StrictUtf8.GetString(body), coverage.SingleOrDefault());
        }
        catch (DecoderFallbackException) { throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation); }
        catch (HttpRequestException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, operation); }
        catch (IOException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, operation); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, operation); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
    }

    internal const string CoverageHeader = "X-Corfedo-Coverage";
    private static readonly UTF8Encoding StrictUtf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    /// <summary>Posts a request the server answers when its wait ends: when the work ends, or at the latest when the credential's admitted
    /// lifetime ends. The request's deadline is therefore that lifetime plus a margin instead of the request timeout.</summary>
    internal Task<TResponse> PostAndWaitAsync<TResponse>(string path, string operation, byte[] body,
        JsonTypeInfo<TResponse> responseType, Action<TResponse> responseValidation, CancellationToken ct) =>
        SendAsync(HttpMethod.Post, path, operation, body, responseType, responseValidation, true, ct);

    internal async Task DeleteAsync(string path, string operation, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.RequestTimeout);
        try
        {
            using var response = await OpenAsync(HttpMethod.Delete, path, operation, null, "application/json", null, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.NoContent) throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, response.StatusCode);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, operation); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
    }

    /// <summary>Opens a server-sent event stream within the request timeout; reading it is bounded by the stream's idle timeout instead.</summary>
    internal async Task<HttpResponseMessage> OpenEventsAsync(HttpMethod method, string path, string operation, byte[]? body, CancellationToken ct)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.RequestTimeout);
        HttpResponseMessage? response = null;
        try
        {
            response = await OpenAsync(method, path, operation, body, "text/event-stream", null, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "text/event-stream"
                || response.Content.Headers.ContentEncoding.Count != 0)
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, response.StatusCode);
            var opened = response;
            response = null;
            return opened;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, operation); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
        finally { response?.Dispose(); }
    }

    internal static byte[] Serialize<T>(T request, JsonTypeInfo<T> type, Action<T> validate, int limit, string operation)
    {
        try
        {
            ArgumentNullException.ThrowIfNull(request);
            validate(request);
            return BoundedBody.Serialize(request, type, limit, operation, CancellationToken.None);
        }
        catch (JsonException) { throw new CorfedoClientException(CorfedoFailure.InvalidRequest, operation); }
    }

    internal async Task<T> SendAsync<T>(HttpMethod method, string path, string operation, byte[]? bytes, JsonTypeInfo<T> type,
        Action<T> validate, bool wait, CancellationToken ct, HttpStatusCode success = HttpStatusCode.OK)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.RequestTimeout);
        try
        {
            using var response = await OpenAsync(method, path, operation, bytes, "application/json", wait ? deadline : null, deadline.Token)
                .ConfigureAwait(false);
            if (response.StatusCode != success) throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, response.StatusCode);
            var body = await BoundedBody.ReadAsync(response.Content, options.MaximumResponseBytes, operation, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            var result = CorfedoJson.Read(body, type, validate);
            deadline.Token.ThrowIfCancellationRequested();
            return result;
        }
        catch (JsonException) { throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation); }
        catch (HttpRequestException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, operation); }
        catch (IOException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, operation); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, operation); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
    }

    // Sends the request and returns a successful response with its headers; a failure response becomes its typed exception. A wait
    // deadline is extended to the credential's remaining lifetime once the credential is known.
    private async Task<HttpResponseMessage> OpenAsync(HttpMethod method, string path, string operation, byte[]? bytes, string accept,
        CancellationTokenSource? wait, CancellationToken ct)
    {
        var target = new Uri(apiBaseUri, path);
        var lease = await credential.AcquireAsync(ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (lease.ExpiresAt <= DateTimeOffset.UtcNow || string.IsNullOrEmpty(lease.Token))
            throw new CorfedoClientException(CorfedoFailure.AuthenticationRequired, operation);
        var first = Interlocked.CompareExchange(ref binding, lease.Binding, null) ?? lease.Binding;
        if (lease.Binding.ApiBaseUri != apiBaseUri || lease.Binding != first)
            throw new CorfedoClientException(CorfedoFailure.ConnectionMismatch, operation);
        wait?.CancelAfter(WaitTimeout(lease.ExpiresAt - DateTimeOffset.UtcNow));
        using var request = new HttpRequestMessage(method, target);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(accept));
        try { request.Headers.Authorization = new AuthenticationHeaderValue(lease.ProofKey is null ? "Bearer" : "DPoP", lease.Token); }
        catch (FormatException) { throw new CorfedoClientException(CorfedoFailure.AuthenticationRequired, operation); }
        if (lease.ProofKey is { } proofKey) request.Headers.Add("DPoP", DpopProof.Create(proofKey, request.Method, target, lease.Token));
        if (bytes is not null)
        {
            request.Content = new ByteArrayContent(bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }
        HttpResponseMessage? response = null;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            var status = response.StatusCode;
            if ((int)status is >= 300 and < 400) throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, status);
            if (status == HttpStatusCode.NoContent && method == HttpMethod.Delete)
            {
                var deleted = response;
                response = null;
                return deleted;
            }
            var correlation = ReadCorrelation(response);
            var retry = response.Headers.RetryAfter?.Delta ?? (response.Headers.RetryAfter?.Date - DateTimeOffset.UtcNow);
            if (retry is { } delay) retry = TimeSpan.FromSeconds(Math.Clamp(delay.TotalSeconds, 0, 86400));
            if (status is HttpStatusCode.OK or HttpStatusCode.Created)
            {
                if (response.Content.Headers.ContentType?.MediaType != accept || response.Content.Headers.ContentEncoding.Count != 0)
                    throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, status, correlationId: correlation);
                var succeeded = response;
                response = null;
                return succeeded;
            }
            // A gateway status without a valid Corfedo error comes from a proxy in front of the API, for example while a replica restarts.
            var gateway = status is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout;
            CorfedoClientException Unrecognized() => gateway
                ? new(CorfedoFailure.ServiceUnavailable, operation, status, correlationId: correlation, retryAfter: retry)
                : new(CorfedoFailure.ProtocolIncompatible, operation, status, correlationId: correlation);
            if (response.Content.Headers.ContentType?.MediaType != "application/json" || response.Content.Headers.ContentEncoding.Count != 0)
                throw Unrecognized();
            var body = await BoundedBody.ReadAsync(response.Content, options.MaximumErrorBytes, operation, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            Models.ApiFailure error;
            try { error = CorfedoJson.Read(body, CorfedoJson.Context.ApiFailure, ModelValidation.Validate); }
            catch (JsonException) when (gateway) { throw Unrecognized(); }
            var category = (status, error.Code) switch
            {
                (HttpStatusCode.Unauthorized, "unauthenticated") => CorfedoFailure.AuthenticationRequired,
                (HttpStatusCode.Forbidden, "permission_denied" or "missing_scope") => CorfedoFailure.AccessDenied,
                (HttpStatusCode.NotFound, "not_found" or "repository_not_found") => CorfedoFailure.ReferenceUnavailable,
                (HttpStatusCode.Gone, "continuation_expired") => CorfedoFailure.ContinuationExpired,
                (HttpStatusCode.Conflict, "conflict" or "revision_changed" or "already_exists") => CorfedoFailure.InvalidRequest,
                (HttpStatusCode.Conflict, "conversation_busy" or "client_message_conflict" or "other_source" or "profile_unavailable") => CorfedoFailure.Conflict,
                (HttpStatusCode.Conflict, "limit_exceeded") => CorfedoFailure.SpendingLimitReached,
                (HttpStatusCode.TooManyRequests, "resource_exhausted") => CorfedoFailure.RateLimited,
                (HttpStatusCode.ServiceUnavailable, "unavailable") => CorfedoFailure.ServiceUnavailable,
                (HttpStatusCode.GatewayTimeout, "deadline_exceeded") => CorfedoFailure.DeadlineExceeded,
                (HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.UnsupportedMediaType,
                    "invalid_argument" or "invalid_host" or "https_required") => CorfedoFailure.InvalidRequest,
                (HttpStatusCode.BadRequest, "ambiguous_repository") => CorfedoFailure.InvalidRequest,
                (HttpStatusCode.InternalServerError, "internal") => CorfedoFailure.ServiceUnavailable,
                _ => CorfedoFailure.ProtocolIncompatible
            };
            if (!Guid.TryParseExact(error.CorrelationId, "D", out var errorCorrelation)
                || (correlation is { } headerId && headerId != errorCorrelation)
                || error.RetryAfterSeconds < 0)
                throw gateway ? Unrecognized() : new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, status);
            retry ??= error.RetryAfterSeconds is { } seconds ? TimeSpan.FromSeconds(Math.Min(seconds, 86400)) : null;
            // Only recognized public codes are exposed; arbitrary error text is never diagnostic output.
            if (category == CorfedoFailure.SpendingLimitReached && error.Limit is null)
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation, status);
            throw new CorfedoClientException(category, operation, status,
                category == CorfedoFailure.ProtocolIncompatible ? null : error.Code, errorCorrelation, retry,
                error.Code is "ambiguous_repository" or "repository_not_found" ? error.Candidates ?? [] : null,
                error.Code == "missing_scope" ? error.Scope : null,
                category == CorfedoFailure.SpendingLimitReached ? error.Limit : null);
        }
        catch (JsonException) { throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, operation); }
        catch (HttpRequestException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, operation); }
        catch (IOException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, operation); }
        finally { response?.Dispose(); }
    }

    // The server ends a wait when the credential's admitted lifetime ends, at most after the maximum stream lifetime.
    private TimeSpan WaitTimeout(TimeSpan remaining) =>
        TimeSpan.FromTicks(Math.Clamp(remaining.Ticks, options.RequestTimeout.Ticks, TimeSpan.FromHours(8).Ticks)) + TimeSpan.FromSeconds(30);

    private static Guid? ReadCorrelation(HttpResponseMessage response)
    {
        if (!response.Headers.TryGetValues("X-Correlation-ID", out var values)) return null;
        var items = values.Take(2).ToArray();
        return items.Length == 1 && Guid.TryParseExact(items[0], "D", out var id) ? id : null;
    }

    public void Dispose() => http.Dispose();
}

/// <summary>An operation's text form and the coverage state sent with it, when the operation has one.</summary>
internal readonly record struct ApiText(string Text, string? Coverage);
