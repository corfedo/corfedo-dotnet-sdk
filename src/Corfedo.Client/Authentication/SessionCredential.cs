using Corfedo.Client.Http;

namespace Corfedo.Client.Authentication;

// A human session. Without a renewal callback it ends at the access token's expiry. With one, the consumer replaces the
// credentials shortly before expiry: it owns refresh, persistence and locking, because a refresh rotates the refresh token.
// A failed renewal fails the client, so no retry replays a refresh whose outcome is unknown.
internal sealed class SessionCredential : ICorfedoCredential, IDisposable
{
    private static readonly TimeSpan RenewalMargin = TimeSpan.FromSeconds(30);
    private readonly CorfedoClientOptions options;
    private readonly HttpMessageHandler? handler;
    private readonly CorfedoSessionRenewal? renew;
    private readonly SemaphoreSlim gate = new(1);
    private CorfedoCredentials session;
    private TokenSet? tokens;
    private CorfedoClientException? failure;

    internal SessionCredential(CorfedoCredentials session, CorfedoClientOptions options, CorfedoSessionRenewal? renew = null,
        HttpMessageHandler? handler = null)
    {
        Validate(session);
        options.Validate();
        (this.session, this.options, this.renew, this.handler) = (session, options, renew, handler);
    }

    internal static void Validate(CorfedoCredentials session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(session.Binding);
        ArgumentNullException.ThrowIfNull(session.Binding.ApiBaseUri);
        var binding = session.Binding;
        EndpointPolicy.ValidateBase(binding.ApiBaseUri);
        EndpointPolicy.ValidateIdentity(binding.Issuer);
        EndpointPolicy.ValidateIdentity(binding.Resource);
        if (string.IsNullOrWhiteSpace(binding.ClientId) || binding.TenantId == Guid.Empty
            || binding.ActorId == Guid.Empty || binding.ClientConnectionId == Guid.Empty || string.IsNullOrEmpty(session.AccessToken))
            throw new ArgumentException("A complete fixed session binding is required.");
    }

    public async ValueTask<AccessTokenLease> AcquireAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (failure is not null) throw failure;
            var expiring = (tokens?.ExpiresAt ?? session.ExpiresAt) <= DateTimeOffset.UtcNow + RenewalMargin;
            if (renew is not null && expiring) await RenewAsync(ct).ConfigureAwait(false);
            else if (tokens is null) tokens = await VerifyAsync(session, ct).ConfigureAwait(false);
            if (tokens!.ExpiresAt <= DateTimeOffset.UtcNow)
                throw new CorfedoClientException(CorfedoFailure.AuthenticationRequired, "getConnection");
            return new(tokens.AccessToken, session.Binding, tokens.ExpiresAt, session.ProofKey);
        }
        finally { gate.Release(); }
    }

    private async Task RenewAsync(CancellationToken ct)
    {
        var current = tokens is null ? session : session with { AccessToken = tokens.AccessToken, ExpiresAt = tokens.ExpiresAt };
        CorfedoCredentials replacement;
        try
        {
            replacement = await renew!(current, ct).ConfigureAwait(false);
            ArgumentNullException.ThrowIfNull(replacement);
            Validate(replacement);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception error)
        {
            failure = new(CorfedoFailure.ReauthorizationRequired, "renewSession", inner: error);
            throw failure;
        }
        if (replacement.Binding != session.Binding)
        {
            failure = new(CorfedoFailure.ConnectionMismatch, "renewSession");
            throw failure;
        }
        // A verification that fails transiently is repeated on the next acquisition without renewing again.
        (session, tokens) = (replacement, null);
        tokens = await VerifyAsync(replacement, ct).ConfigureAwait(false);
    }

    private async Task<TokenSet> VerifyAsync(CorfedoCredentials credentials, CancellationToken ct)
    {
        var supplied = new TokenSet(credentials.AccessToken, credentials.RefreshToken, credentials.ExpiresAt) { ProofKey = credentials.ProofKey };
        var info = await CorfedoAuthentication.InspectAsync(credentials.Binding, supplied, options, handler, ct).ConfigureAwait(false);
        if (!credentials.Binding.Matches(info))
        {
            failure = new(CorfedoFailure.ConnectionMismatch, "getConnection");
            throw failure;
        }
        return CorfedoAuthentication.Verified(supplied, info);
    }

    public void Dispose() => gate.Dispose();
}
