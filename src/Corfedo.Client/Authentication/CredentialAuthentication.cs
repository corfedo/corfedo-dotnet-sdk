using Corfedo.Client.Http;

namespace Corfedo.Client.Authentication;

public static partial class CorfedoAuthentication
{
    /// <summary>Verifies supplied credentials and bounds their expiry by the server connection.
    /// A complete fixed session binding is required.</summary>
    public static Task<CorfedoCredentials> VerifyAsync(CorfedoCredentials credentials,
        CorfedoClientOptions? clientOptions = null, CancellationToken cancellationToken = default)
        => VerifyCoreAsync(credentials, clientOptions, null, cancellationToken);

    internal static async Task<CorfedoCredentials> VerifyCoreAsync(CorfedoCredentials credentials,
        CorfedoClientOptions? clientOptions, HttpMessageHandler? apiHandler, CancellationToken ct)
        => (await VerifyConnectionCoreAsync(credentials, clientOptions, apiHandler, ct).ConfigureAwait(false)).Credentials;

    internal static async Task<(CorfedoCredentials Credentials, Corfedo.Client.Models.ConnectionInfo Connection)> VerifyConnectionCoreAsync(
        CorfedoCredentials credentials, CorfedoClientOptions? clientOptions, HttpMessageHandler? apiHandler, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(credentials.Binding);
        var binding = credentials.Binding;
        SessionCredential.Validate(credentials);
        var tokens = new TokenSet(credentials.AccessToken, credentials.RefreshToken, credentials.ExpiresAt) { ProofKey = credentials.ProofKey };
        var info = await InspectAsync(binding, tokens, clientOptions ?? new(), apiHandler, ct).ConfigureAwait(false);
        if (!binding.Matches(info))
            throw new CorfedoClientException(CorfedoFailure.ConnectionMismatch, "getConnection");
        return (credentials with
        {
            ExpiresAt = Verified(tokens, info).ExpiresAt
        }, info);
    }

    /// <summary>Performs one refresh and returns replacement credentials without persistence or API inspection.
    /// Retain the replacement before calling VerifyAsync or opening a client; do not replay an ambiguous refresh.</summary>
    public static Task<CorfedoCredentials> RefreshAsync(CorfedoCredentials credentials,
        CorfedoClientOptions? clientOptions = null, CancellationToken cancellationToken = default)
        => RefreshCoreAsync(credentials, clientOptions, null, null, cancellationToken);

    internal static async Task<CorfedoCredentials> RefreshCoreAsync(CorfedoCredentials credentials,
        CorfedoClientOptions? clientOptions, HttpMessageHandler? oauthHandler,
        OpenIddict.Abstractions.OpenIddictConfiguration? configuration, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        ArgumentNullException.ThrowIfNull(credentials.Binding);
        var binding = credentials.Binding;
        EndpointPolicy.ValidateBase(binding.ApiBaseUri);
        EndpointPolicy.ValidateIdentity(binding.Issuer);
        EndpointPolicy.ValidateIdentity(binding.Resource);
        if (string.IsNullOrWhiteSpace(binding.ClientId) || binding.TenantId == Guid.Empty
            || binding.ActorId == Guid.Empty || binding.ClientConnectionId == Guid.Empty)
            throw new ArgumentException("A complete fixed connection binding is required.");
        if (string.IsNullOrEmpty(credentials.RefreshToken))
            throw new CorfedoClientException(CorfedoFailure.ReauthorizationRequired, "refresh");
        var options = clientOptions ?? new();
        options.Validate();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(options.RequestTimeout);
        using var oauth = new OAuthClient(binding.Issuer, binding.ClientId, binding.Resource, [],
            testingHandler: oauthHandler, testingConfiguration: configuration, proofKey: credentials.ProofKey);
        try
        {
            var tokens = await oauth.RefreshAsync(credentials.RefreshToken, deadline.Token).ConfigureAwait(false);
            return credentials with { AccessToken = tokens.AccessToken, RefreshToken = tokens.RefreshToken, ExpiresAt = tokens.ExpiresAt };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, "refresh"); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
    }
}
