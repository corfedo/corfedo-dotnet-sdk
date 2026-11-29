using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.IdentityModel.Tokens;

namespace Corfedo.Client.Authentication;

/// <summary>Signs ES256 proofs without requiring export of private key material.</summary>
public abstract class CorfedoProofKey : IDisposable
{
    public abstract JsonWebKey PublicJwk { get; }
    /// <summary>Returns a 64-byte IEEE P1363 signature over the supplied message.</summary>
    public abstract byte[] Sign(ReadOnlySpan<byte> message);
    public virtual void Dispose() { }
    public static CorfedoProofKey CreateInMemory() => new DpopProofKey();
}

internal sealed class DpopProofKey : CorfedoProofKey
{
    private readonly ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly object gate = new();
    public override JsonWebKey PublicJwk
    {
        get
        {
            lock (gate)
            {
                var point = key.ExportParameters(false).Q;
                return new() { Kty = "EC", Crv = "P-256", X = Base64UrlEncoder.Encode(point.X!), Y = Base64UrlEncoder.Encode(point.Y!) };
            }
        }
    }
    public override byte[] Sign(ReadOnlySpan<byte> message)
    {
        lock (gate) return key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
    public override void Dispose() { lock (gate) key.Dispose(); }
}

internal static class DpopProof
{
    internal static string Thumbprint(string x, string y) => Base64UrlEncoder.Encode(SHA256.HashData(
        Encoding.UTF8.GetBytes($"{{\"crv\":\"P-256\",\"kty\":\"EC\",\"x\":\"{x}\",\"y\":\"{y}\"}}")));

    internal static byte[] Coordinate(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Any(c => !(char.IsAsciiLetterOrDigit(c) || c is '-' or '_')))
            throw new ArgumentException("A canonical P-256 coordinate is required.");
        var bytes = Base64UrlEncoder.DecodeBytes(text);
        if (bytes.Length != 32 || Base64UrlEncoder.Encode(bytes) != text)
            throw new ArgumentException("A canonical P-256 coordinate is required.");
        return bytes;
    }
    internal static string Create(CorfedoProofKey key, HttpMethod method, Uri target, string? token = null)
    {
        var jwk = key.PublicJwk;
        if (jwk.Kty != "EC" || jwk.Crv != "P-256" || !string.IsNullOrEmpty(jwk.D))
            throw new ArgumentException("A public P-256 proof key is required.");
        using var publicKey = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256,
            Q = new() { X = Coordinate(jwk.X), Y = Coordinate(jwk.Y) } });
        using var header = new MemoryStream();
        using (var writer = new Utf8JsonWriter(header))
        {
            writer.WriteStartObject(); writer.WriteString("typ", "dpop+jwt"); writer.WriteString("alg", "ES256");
            writer.WriteStartObject("jwk"); writer.WriteString("kty", "EC"); writer.WriteString("crv", "P-256");
            writer.WriteString("x", jwk.X); writer.WriteString("y", jwk.Y); writer.WriteEndObject(); writer.WriteEndObject();
        }
        using var payload = new MemoryStream();
        using (var writer = new Utf8JsonWriter(payload))
        {
            writer.WriteStartObject(); writer.WriteString("jti", Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(16)));
            writer.WriteString("htm", method.Method); writer.WriteString("htu", target.GetLeftPart(UriPartial.Path));
            writer.WriteNumber("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            if (token is not null) writer.WriteString("ath", Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(token))));
            writer.WriteEndObject();
        }
        var input = Base64UrlEncoder.Encode(header.ToArray()) + "." + Base64UrlEncoder.Encode(payload.ToArray());
        var signature = key.Sign(Encoding.ASCII.GetBytes(input));
        if (signature.Length != 64) throw new CryptographicException("An ES256 proof signature must have 64 bytes.");
        return input + "." + Base64UrlEncoder.Encode(signature);
    }
}
