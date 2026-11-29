using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Corfedo.Client.Http;
using Microsoft.IdentityModel.Tokens;

namespace Corfedo.Client.Authentication;

/// <summary>Immutable API-key material and fixed connection binding. Each client imports its own signing key.</summary>
public sealed class CorfedoApiKey
{
    private const string InvalidMessage = "The API-key file is invalid.";
    private readonly ECParameters parameters;
    public Uri ApiBaseUri { get; }
    public string ClientId { get; }
    public string KeyId { get; }
    public Guid ClientConnectionId { get; }
    public Guid TenantId { get; }
    public Guid ActorId { get; }
    private CorfedoApiKey(ApiKeyFile file, ECParameters parameters)
    {
        this.parameters = parameters;
        ApiBaseUri = file.ApiBaseUri; ClientId = file.ClientId; KeyId = file.Key.Kid;
        ClientConnectionId = file.ClientConnectionId; TenantId = file.TenantId; ActorId = file.ActorId;
    }
    public static CorfedoApiKey FromJson(string json)
    {
        try
        {
            var file = JsonSerializer.Deserialize(json, ApiKeyJson.Default.ApiKeyFile) ?? throw new ArgumentException();
            EndpointPolicy.ValidateBase(file.ApiBaseUri);
            if (file.Type != "corfedo_api_key" || string.IsNullOrEmpty(file.ClientId) || file.ClientId.Length > 100
                || file.ClientId.Any(c => char.IsWhiteSpace(c) || char.IsControl(c))
                || file.ClientConnectionId == Guid.Empty || file.TenantId == Guid.Empty || file.ActorId == Guid.Empty)
                throw new ArgumentException();
            var key = file.Key;
            if (key.Kty != "EC" || key.Crv != "P-256" || key.Kid != DpopProof.Thumbprint(key.X, key.Y)) throw new ArgumentException();
            var parameters = new ECParameters { Curve = ECCurve.NamedCurves.nistP256,
                Q = new() { X = DpopProof.Coordinate(key.X), Y = DpopProof.Coordinate(key.Y) }, D = DpopProof.Coordinate(key.D) };
            using var imported = ECDsa.Create(parameters);
            using var derived = ECDsa.Create(new ECParameters { Curve = parameters.Curve, D = parameters.D });
            var point = derived.ExportParameters(false).Q;
            if (!parameters.Q.X.AsSpan().SequenceEqual(point.X) || !parameters.Q.Y.AsSpan().SequenceEqual(point.Y)) throw new ArgumentException();
            return new(file, parameters);
        }
        catch (Exception error) when (error is ArgumentException or JsonException or CryptographicException or FormatException or InvalidOperationException)
        { throw new ArgumentException(InvalidMessage); }
    }
    public static async Task<CorfedoApiKey> FromFileAsync(string path, CancellationToken cancellationToken = default)
    {
        byte[]? bytes = null; char[]? chars = null;
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.Asynchronous);
            if (stream.Length is < 1 or > 65536) throw new ArgumentException(InvalidMessage);
            bytes = new byte[(int)stream.Length]; await stream.ReadExactlyAsync(bytes, cancellationToken).ConfigureAwait(false);
            var encoding = new UTF8Encoding(false, true); chars = new char[encoding.GetCharCount(bytes)]; encoding.GetChars(bytes, chars);
            return FromJson(new string(chars));
        }
        catch (DecoderFallbackException) { throw new ArgumentException(InvalidMessage); }
        finally
        {
            if (bytes is not null) CryptographicOperations.ZeroMemory(bytes);
            if (chars is not null) CryptographicOperations.ZeroMemory(MemoryMarshal.AsBytes(chars.AsSpan()));
        }
    }
    internal (AsymmetricAlgorithm Crypto, SigningCredentials Signing) CreateSigningKey()
    {
        var crypto = ECDsa.Create(parameters);
        var key = new ECDsaSecurityKey(crypto) { KeyId = KeyId, CryptoProviderFactory = new() { CacheSignatureProviders = false } };
        return (crypto, new(key, SecurityAlgorithms.EcdsaSha256));
    }
    public override string ToString() => $"[API key {ClientId}/{KeyId}]";
}

internal sealed record ApiKeyFile
{
    public required string Type { get; init; }
    public required Uri ApiBaseUri { get; init; }
    public required string ClientId { get; init; }
    public required Guid ClientConnectionId { get; init; }
    public required Guid TenantId { get; init; }
    public required Guid ActorId { get; init; }
    public required ApiKeyJwk Key { get; init; }
}
internal sealed record ApiKeyJwk
{
    public required string Kty { get; init; }
    public required string Crv { get; init; }
    public required string Kid { get; init; }
    public required string X { get; init; }
    public required string Y { get; init; }
    public required string D { get; init; }
}
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    RespectNullableAnnotations = true, AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(ApiKeyFile))]
internal partial class ApiKeyJson : JsonSerializerContext;
