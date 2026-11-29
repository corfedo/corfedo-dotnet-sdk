using Corfedo.Client.Models;

namespace Corfedo.Client.Authentication;

public sealed record ConnectionBinding
{
    public required Uri ApiBaseUri { get; init; }
    public required string Issuer { get; init; }
    public required string Resource { get; init; }
    public required string ClientId { get; init; }
    public required Guid TenantId { get; init; }
    public required Guid ActorId { get; init; }
    public required Guid ClientConnectionId { get; init; }

    internal bool Matches(ConnectionInfo info) => info.TenantId == TenantId && info.ActorId == ActorId
        && info.ClientConnectionId == ClientConnectionId && info.ClientId == ClientId && info.Resource == Resource;
}

// Each transport request obtains a lease for its fixed, verified connection.
internal interface ICorfedoCredential
{
    ValueTask<AccessTokenLease> AcquireAsync(CancellationToken cancellationToken);
}

internal sealed class AccessTokenLease(string token, ConnectionBinding binding, DateTimeOffset expiresAt, CorfedoProofKey? proofKey = null)
{
    internal CorfedoProofKey? ProofKey { get; } = proofKey;
    internal string Token { get; } = token;
    internal ConnectionBinding Binding { get; } = binding;
    internal DateTimeOffset ExpiresAt { get; } = expiresAt;
    public override string ToString() => "[credential redacted]";
}
