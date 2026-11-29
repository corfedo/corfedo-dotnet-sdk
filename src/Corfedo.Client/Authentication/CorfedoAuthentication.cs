using Corfedo.Client.Http;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Microsoft.IdentityModel.Tokens;

namespace Corfedo.Client.Authentication;

public static partial class CorfedoAuthentication
{
    /// <summary>Explicitly opens the system browser and returns verified credentials to the consumer.</summary>
    public static Task<CorfedoCredentials> SignInAsync(HumanAuthenticationOptions authentication,
        CorfedoClientOptions? clientOptions = null, CancellationToken cancellationToken = default)
        => SignInCoreAsync(authentication, clientOptions, null, null, null, null, cancellationToken);

    internal static async Task<CorfedoCredentials> SignInCoreAsync(HumanAuthenticationOptions authentication,
        CorfedoClientOptions? clientOptions, HttpMessageHandler? oauthHandler,
        HttpMessageHandler? apiHandler, OpenIddict.Abstractions.OpenIddictConfiguration? configuration,
        Func<OpenIddict.Client.OpenIddictClientEvents.ApplyAuthorizationRequestContext, ValueTask>? browser, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(authentication);
        authentication.Validate();
        var options = clientOptions ?? new();
        options.Validate();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(TimeSpan.FromMinutes(5));
        var proofKey = authentication.ProofKey ?? CorfedoProofKey.CreateInMemory();
        var transferred = false;
        try
        {
            var identity = await DiscoverCoreAsync(authentication.ApiBaseUri, options, apiHandler, deadline.Token).ConfigureAwait(false);
            await using var oauth = new OAuthClient(identity.Issuer, authentication.ClientId, identity.Resource,
                authentication.Scopes, testingHandler: oauthHandler, testingConfiguration: configuration,
                redirectUri: authentication.RedirectUri, testingBrowser: browser, proofKey: proofKey,
                openBrowser: authentication.OpenBrowser, browserSignInStarted: authentication.BrowserSignInStarted);
            var tokens = await oauth.SignInAsync(deadline.Token).ConfigureAwait(false);
            var provisional = new ConnectionBinding
            {
                ApiBaseUri = authentication.ApiBaseUri, Issuer = identity.Issuer, Resource = identity.Resource,
                ClientId = authentication.ClientId, TenantId = authentication.TenantId ?? Guid.Empty,
                ActorId = Guid.Empty, ClientConnectionId = Guid.Empty
            };
            var info = await InspectAsync(provisional, tokens, options, apiHandler, deadline.Token).ConfigureAwait(false);
            if ((authentication.TenantId is { } tenant && info.TenantId != tenant)
                || info.ClientId != provisional.ClientId || info.Resource != provisional.Resource
                || (authentication.ActorId is { } actor && info.ActorId != actor))
                throw new CorfedoClientException(CorfedoFailure.ConnectionMismatch, "signIn");
            var verified = Verified(tokens, info);
            var binding = provisional with { TenantId = info.TenantId, ActorId = info.ActorId, ClientConnectionId = info.ClientConnectionId };
            transferred = true;
            return new() { ProofKey = proofKey, Binding = binding, AccessToken = verified.AccessToken,
                RefreshToken = verified.RefreshToken, ExpiresAt = verified.ExpiresAt };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && deadline.IsCancellationRequested)
        { throw new CorfedoClientException(CorfedoFailure.DeadlineExceeded, "signIn"); }
        catch (OperationCanceledException) { throw new OperationCanceledException(ct); }
        finally { if (!transferred && authentication.ProofKey is null) proofKey.Dispose(); }
    }

    internal static TokenSet Verified(TokenSet tokens, ConnectionInfo info)
    {
        if (info.ExpiresAt <= DateTimeOffset.UtcNow) throw new CorfedoClientException(CorfedoFailure.AuthenticationRequired, "getConnection");
        return tokens with { ExpiresAt = tokens.ExpiresAt < info.ExpiresAt ? tokens.ExpiresAt : info.ExpiresAt };
    }

    internal static async Task<ConnectionInfo> InspectAsync(ConnectionBinding binding, TokenSet tokens,
        CorfedoClientOptions options, HttpMessageHandler? handler, CancellationToken ct)
    {
        using var transport = new ApiTransport(binding.ApiBaseUri, new FixedCredential(binding, tokens), options, handler);
        var info = await transport.GetAsync("api/v1/connection", "getConnection", CorfedoJson.Context.ConnectionInfo,
            ModelValidation.Validate, ct).ConfigureAwait(false);
        if (info.DpopBound != (tokens.ProofKey is not null))
            throw new CorfedoClientException(CorfedoFailure.ConnectionMismatch, "getConnection");
        return info;
    }

    private sealed class FixedCredential(ConnectionBinding binding, TokenSet tokens) : ICorfedoCredential
    {
        public ValueTask<AccessTokenLease> AcquireAsync(CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult(new AccessTokenLease(tokens.AccessToken, binding, tokens.ExpiresAt, tokens.ProofKey));
        }
    }

}
