using System.Security.Cryptography;
using Corfedo.Client.Http;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;

namespace Corfedo.Client.Authentication;

internal sealed class ApiKeyCredential : ICorfedoCredential, IDisposable
{
    private readonly Uri apiBaseUri;
    private readonly CorfedoApiKey key;
    private readonly CorfedoClientOptions options;
    private readonly HttpMessageHandler? apiHandler;
    private readonly HttpMessageHandler? oauthHandler;
    private readonly OpenIddictConfiguration? configuration;
    private readonly AsymmetricAlgorithm crypto;
    private readonly SigningCredentials signing;
    private readonly CorfedoProofKey proofKey;
    private readonly SemaphoreSlim gate = new(1);
    private OAuthClient? oauth;
    private ConnectionBinding? binding;
    private TokenSet? tokens;
    private bool quarantined;

    internal ApiKeyCredential(Uri apiBaseUri, CorfedoApiKey key, CorfedoClientOptions options,
        HttpMessageHandler? apiHandler = null, HttpMessageHandler? oauthHandler = null, OpenIddictConfiguration? configuration = null)
    {
        ArgumentNullException.ThrowIfNull(apiBaseUri);
        ArgumentNullException.ThrowIfNull(key);
        EndpointPolicy.ValidateBase(apiBaseUri);
        if (key.ApiBaseUri != apiBaseUri) throw new ArgumentException("The API URL must match the key file.");
        options.Validate();
        (this.apiBaseUri, this.key, this.options, this.apiHandler, this.oauthHandler, this.configuration) =
            (apiBaseUri, key, options, apiHandler, oauthHandler, configuration);
        (crypto, signing) = key.CreateSigningKey();
        proofKey = CorfedoProofKey.CreateInMemory();
    }

    public async ValueTask<AccessTokenLease> AcquireAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (quarantined) throw new CorfedoClientException(CorfedoFailure.ReauthorizationRequired, "authenticateApiKey");
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(options.RequestTimeout);
            try
            {
                if (binding is null)
                {
                    var identity = await CorfedoAuthentication.DiscoverCoreAsync(apiBaseUri, options, apiHandler, deadline.Token).ConfigureAwait(false);
                    var candidate = new OAuthClient(identity.Issuer, key.ClientId, identity.Resource, [], signing, oauthHandler, configuration, proofKey: proofKey);
                    try
                    {
                        var acquired = await candidate.AcquireApiKeyAsync(deadline.Token).ConfigureAwait(false);
                        var provisional = new ConnectionBinding { ApiBaseUri = apiBaseUri, Issuer = identity.Issuer, Resource = identity.Resource,
                            ClientId = key.ClientId, TenantId = Guid.Empty, ActorId = Guid.Empty, ClientConnectionId = Guid.Empty };
                        var info = await CorfedoAuthentication.InspectAsync(provisional, acquired, options, apiHandler, deadline.Token).ConfigureAwait(false);
                        if (info.Kind != "apiKey" || !info.DpopBound || info.ClientId != key.ClientId || info.Resource != identity.Resource || info.ClientConnectionId != key.ClientConnectionId
                            || info.TenantId != key.TenantId || info.ActorId != key.ActorId)
                            throw new CorfedoClientException(CorfedoFailure.ConnectionMismatch, "getConnection");
                        var verified = CorfedoAuthentication.Verified(acquired, info);
                        deadline.Token.ThrowIfCancellationRequested();
                        tokens = verified;
                        binding = provisional with { TenantId = info.TenantId, ActorId = info.ActorId, ClientConnectionId = info.ClientConnectionId };
                        oauth = candidate;
                    }
                    catch { candidate.Dispose(); throw; }
                }
                else if (tokens!.ExpiresAt <= DateTimeOffset.UtcNow.AddSeconds(30))
                {
                    var replacement = await oauth!.AcquireApiKeyAsync(deadline.Token).ConfigureAwait(false);
                    var info = await CorfedoAuthentication.InspectAsync(binding, replacement, options, apiHandler, deadline.Token).ConfigureAwait(false);
                    if (!binding.Matches(info))
                    {
                        quarantined = true;
                        throw new CorfedoClientException(CorfedoFailure.ConnectionMismatch, "authenticateApiKey");
                    }
                    tokens = CorfedoAuthentication.Verified(replacement, info);
                }
                return new(tokens!.AccessToken, binding!, tokens.ExpiresAt, proofKey);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
            { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, "authenticateApiKey"); }
            catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
        }
        finally { gate.Release(); }
    }
    public void Dispose() { oauth?.Dispose(); crypto.Dispose(); proofKey.Dispose(); gate.Dispose(); }
}
