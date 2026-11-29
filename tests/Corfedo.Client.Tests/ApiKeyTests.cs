using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Corfedo.Client.Authentication;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Corfedo.Client.Tests;

public sealed class ApiKeyTests
{
    [Fact]
    public void Valid_keys_are_immutable_and_redacted()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = CorfedoApiKey.FromJson(AuthScenarios.ApiKeyJson(new ECDsaSecurityKey(ec)));
        var point = ec.ExportParameters(false).Q;
        Assert.Equal(Fixtures.Binding.ClientId, key.ClientId);
        Assert.Equal(DpopProof.Thumbprint(Base64UrlEncoder.Encode(point.X!), Base64UrlEncoder.Encode(point.Y!)), key.KeyId);
        Assert.Equal(Fixtures.Binding.ApiBaseUri, key.ApiBaseUri); Assert.Equal(Fixtures.Binding.ClientConnectionId, key.ClientConnectionId);
        Assert.Equal(Fixtures.Binding.TenantId, key.TenantId); Assert.Equal(Fixtures.Binding.ActorId, key.ActorId);
        Assert.Equal($"[API key {key.ClientId}/{key.KeyId}]", key.ToString());
        using var first = key.CreateSigningKey().Crypto; using var second = key.CreateSigningKey().Crypto; Assert.NotSame(first, second);
    }
    [Fact]
    public void Malformed_keys_never_echo_input()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256); using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var valid = AuthScenarios.ApiKeyJson(new ECDsaSecurityKey(ec));
        var defects = new Action<JsonNode>[] {
            n => n["type"] = "secret-type", n => n["version"] = 1, n => n["unknown"] = "secret-unknown",
            n => n["clientId"] = " ", n => n["clientId"] = new string('a', 101), n => n["clientId"] = "a\u0001",
            n => n["key"]!["unknown"] = true, n => n["key"]!.AsObject().Remove("kid"), n => n["key"]!["kid"] = "",
            n => n["key"]!["kid"] = new string('a',129), n => n["key"]!["kid"] = "a\u0001",
            n => n["key"]!["crv"] = "P-384", n => n["key"]!["d"] = "secret-invalid-base64!",
            n => n["key"]!["x"] = "AQ", n => n["key"]!["alg"] = "RS256", n => n["key"]!["use"] = "enc",
            n => n["key"]!["key_ops"] = new JsonArray("decrypt"), n => n["key"]!["alg"] = null,
            n => n["key"]!["d"] = Base64UrlEncoder.Encode(other.ExportParameters(true).D!), n => n["key"] = null,
            n => n["apiBaseUri"] = "http://acme.corfedo.example/", n => n["apiBaseUri"] = "https://user:secret@acme.corfedo.example/",
            n => n["clientConnectionId"] = Guid.Empty.ToString(), n => n["tenantId"] = Guid.Empty.ToString(), n => n["actorId"] = Guid.Empty.ToString()
        };
        foreach (var defect in defects)
        {
            var node = JsonNode.Parse(valid)!; defect(node);
            var error = Assert.Throws<ArgumentException>(() => CorfedoApiKey.FromJson(node.ToJsonString()));
            Assert.Equal("The API-key file is invalid.", error.Message); Assert.Null(error.InnerException);
        }
        foreach (var member in new[] { "type", "apiBaseUri", "clientId", "clientConnectionId", "tenantId", "actorId", "key" })
        {
            var node = JsonNode.Parse(valid)!.AsObject(); node.Remove(member);
            Assert.Throws<ArgumentException>(() => CorfedoApiKey.FromJson(node.ToJsonString()));
        }
        foreach (var json in new[] { valid.Replace("\"kty\":\"EC\"", "\"kty\":\"EC\",\"kty\":\"EC\""), "{}", "null", "{" })
            Assert.Throws<ArgumentException>(() => CorfedoApiKey.FromJson(json));
        using var rsa = RSA.Create(2048);
        Assert.Throws<ArgumentException>(() => CorfedoApiKey.FromJson(AuthScenarios.ApiKeyJson(new RsaSecurityKey(rsa))));
    }
    [Fact]
    public async Task File_loading_bounds_the_file_and_rejects_invalid_utf8()
    {
        var path = Path.GetTempFileName();
        try
        {
            using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            File.WriteAllText(path, AuthScenarios.ApiKeyJson(new ECDsaSecurityKey(ec)));
            var key = await CorfedoApiKey.FromFileAsync(path); Assert.Equal(Fixtures.Binding.ClientId, key.ClientId);
            using var client = await CorfedoClient.FromApiKeyFileAsync(path);
            File.WriteAllBytes(path, [0xff]); await Assert.ThrowsAsync<ArgumentException>(() => CorfedoApiKey.FromFileAsync(path));
            File.WriteAllBytes(path, new byte[65537]); await Assert.ThrowsAsync<ArgumentException>(() => CorfedoApiKey.FromFileAsync(path));
        }
        finally { File.Delete(path); }
    }
}
