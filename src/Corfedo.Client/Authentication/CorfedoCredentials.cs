namespace Corfedo.Client.Authentication;

/// <summary>Credentials supplied or retained by the consumer. The SDK does not persist them.</summary>
public sealed record CorfedoCredentials
{
    public required ConnectionBinding Binding { get; init; }
    public required string AccessToken { get; init; }
    public required DateTimeOffset ExpiresAt { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public CorfedoProofKey? ProofKey { get; init; }
    public string? RefreshToken { get; init; }

    public override string ToString() => "[credentials redacted]";
}
