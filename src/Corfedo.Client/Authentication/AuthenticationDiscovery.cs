using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Corfedo.Client.Http;

namespace Corfedo.Client.Authentication;

/// <summary>Public authentication configuration advertised by the selected workspace.</summary>
public sealed record AuthenticationDiscovery
{
    public required string Issuer { get; init; }
    public required string Resource { get; init; }
}

public static partial class CorfedoAuthentication
{
    /// <summary>Discovers issuer and audience from the API, without credentials or persistence.</summary>
    public static Task<AuthenticationDiscovery> DiscoverAsync(Uri apiBaseUri,
        CorfedoClientOptions? clientOptions = null, CancellationToken cancellationToken = default)
        => DiscoverCoreAsync(apiBaseUri, clientOptions ?? new(), null, cancellationToken);

    internal static async Task<AuthenticationDiscovery> DiscoverCoreAsync(Uri apiBaseUri,
        CorfedoClientOptions options, HttpMessageHandler? handler, CancellationToken ct)
    {
        EndpointPolicy.ValidateBase(apiBaseUri);
        options.Validate();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.RequestTimeout);
        using var http = new HttpClient(handler ?? EndpointPolicy.CreateHandler(), disposeHandler: handler is null) { Timeout = Timeout.InfiniteTimeSpan };
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(apiBaseUri, "api/v1/authentication"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        try
        {
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "discoverAuthentication", response.StatusCode);
            if (response.StatusCode is HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout)
                throw new CorfedoClientException(CorfedoFailure.ServiceUnavailable, "discoverAuthentication", response.StatusCode);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentType?.MediaType != "application/json"
                || response.Content.Headers.ContentEncoding.Count != 0)
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "discoverAuthentication", response.StatusCode);
            var bytes = await BoundedBody.ReadAsync(response.Content, 16 * 1024, "discoverAuthentication", deadline.Token).ConfigureAwait(false);
            var result = JsonSerializer.Deserialize(bytes, AuthenticationJson.Default.AuthenticationDiscovery)
                ?? throw new JsonException("Authentication metadata is required.");
            try { EndpointPolicy.ValidateIdentity(result.Issuer); EndpointPolicy.ValidateIdentity(result.Resource); }
            catch (ArgumentException) { throw new JsonException("Authentication identities must be HTTPS URLs."); }
            deadline.Token.ThrowIfCancellationRequested();
            // The issuer is the workspace's current address; a previous address keeps working but should be replaced.
            if (result.Issuer != apiBaseUri.AbsoluteUri)
                Trace.TraceWarning($"The Corfedo workspace at {apiBaseUri.AbsoluteUri} is now at {result.Issuer}; update the configured address.");
            return result;
        }
        catch (JsonException) { throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "discoverAuthentication"); }
        catch (HttpRequestException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "discoverAuthentication"); }
        catch (IOException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "discoverAuthentication"); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, "discoverAuthentication"); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true, AllowDuplicateProperties = false)]
[JsonSerializable(typeof(AuthenticationDiscovery))]
internal partial class AuthenticationJson : JsonSerializerContext;
