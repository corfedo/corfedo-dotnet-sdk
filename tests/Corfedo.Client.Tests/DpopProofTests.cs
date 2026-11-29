using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Corfedo.Client.Authentication;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Corfedo.Client.Tests;

[Trait("Category", "Unit")]
public sealed class DpopProofTests
{
    [Fact]
    public void Proofs_are_public_es256_signed_unique_and_bind_method_url_and_token()
    {
        using var key = CorfedoProofKey.CreateInMemory();
        var target = new Uri("https://API.EXAMPLE:443/deployment/api/v1/repositories?limit=10#fragment");
        var proof = DpopProof.Create(key, HttpMethod.Get, target, "secret-access-token");
        var parts = proof.Split('.');
        using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[0]));
        using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[1]));
        Assert.Equal("dpop+jwt", header.RootElement.GetProperty("typ").GetString());
        Assert.Equal("ES256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal(["crv", "kty", "x", "y"], header.RootElement.GetProperty("jwk").EnumerateObject().Select(x => x.Name).Order().ToArray());
        Assert.Equal("GET", payload.RootElement.GetProperty("htm").GetString());
        Assert.Equal("https://api.example/deployment/api/v1/repositories", payload.RootElement.GetProperty("htu").GetString());
        Assert.Equal(Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes("secret-access-token"))), payload.RootElement.GetProperty("ath").GetString());
        Assert.InRange(payload.RootElement.GetProperty("iat").GetInt64(), DateTimeOffset.UtcNow.AddSeconds(-5).ToUnixTimeSeconds(), DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Assert.Equal(16, Base64UrlEncoder.DecodeBytes(payload.RootElement.GetProperty("jti").GetString()!).Length);
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256,
            Q = new() { X = Base64UrlEncoder.DecodeBytes(key.PublicJwk.X), Y = Base64UrlEncoder.DecodeBytes(key.PublicJwk.Y) } });
        Assert.True(verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64UrlEncoder.DecodeBytes(parts[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        var second = DpopProof.Create(key, HttpMethod.Post, new("https://issuer.example/connect/token"));
        using var tokenPayload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(second.Split('.')[1]));
        Assert.False(tokenPayload.RootElement.TryGetProperty("ath", out _));
        Assert.NotEqual(payload.RootElement.GetProperty("jti").GetString(), tokenPayload.RootElement.GetProperty("jti").GetString());
    }

    [Theory]
    [InlineData("Bearer")] [InlineData("")] [InlineData("unsupported")]
    public async Task Sending_a_proof_requires_a_dpop_token_response(string tokenType)
    {
        using var proof = CorfedoProofKey.CreateInMemory();
        var handler = new ScriptedHandler((request, _) =>
        {
            Assert.Single(request.Headers.GetValues("DPoP"));
            return Task.FromResult(Fixtures.Response($"{{\"access_token\":\"token\",\"expires_in\":3600,\"token_type\":\"{tokenType}\"}}"));
        });
        using var oauth = new OAuthClient(Fixtures.Binding.Issuer, Fixtures.Binding.ClientId, Fixtures.Binding.Resource, [],
            testingHandler: handler, testingConfiguration: AuthScenarios.Configuration(), proofKey: proof);
        var failure = await Assert.ThrowsAsync<CorfedoClientException>(() => oauth.AcquireApiKeyAsync(default));
        Assert.Equal(CorfedoFailure.ProtocolIncompatible, failure.Failure); Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData("clientConnectionId")] [InlineData("tenantId")] [InlineData("actorId")]
    public async Task Key_file_binding_mismatch_is_rejected_on_first_use(string member)
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = CorfedoApiKey.FromJson(AuthScenarios.ApiKeyJson(new ECDsaSecurityKey(signing)));
        var api = new ScriptedHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/authentication", StringComparison.Ordinal)) return Task.FromResult(Fixtures.Response(AuthScenarios.Metadata));
            var node = System.Text.Json.Nodes.JsonNode.Parse(Fixtures.Connection(dpopBound: true, kind: "apiKey"))!;
            node[member] = Guid.NewGuid().ToString(); return Task.FromResult(Fixtures.Response(node.ToJsonString()));
        });
        var token = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response("{\"access_token\":\"token\",\"expires_in\":3600,\"token_type\":\"DPoP\"}")));
        using var client = AuthScenarios.ApiKey(key, api, token);
        Assert.Equal(CorfedoFailure.ConnectionMismatch, (await Assert.ThrowsAsync<CorfedoClientException>(() => client.Connection.GetAsync())).Failure);
    }

    [Fact]
    public async Task Token_and_api_proofs_share_one_key_and_a_copied_token_without_it_is_rejected()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = CorfedoApiKey.FromJson(AuthScenarios.ApiKeyJson(new ECDsaSecurityKey(signing)));
        JsonWebKey? issuedKey = null; var ids = new HashSet<string>();
        var token = new ScriptedHandler((request, _) =>
        {
            using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(Assert.Single(request.Headers.GetValues("DPoP")).Split('.')[0]));
            issuedKey = new(header.RootElement.GetProperty("jwk").GetRawText());
            Assert.NotEqual(key.KeyId, DpopProof.Thumbprint(issuedKey.X, issuedKey.Y));
            Assert.True(ValidProof(request, issuedKey, null, ids));
            return Task.FromResult(Fixtures.Response("{\"access_token\":\"bound-token\",\"expires_in\":3600,\"token_type\":\"DPoP\"}"));
        });
        var api = new ScriptedHandler((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/authentication", StringComparison.Ordinal)) return Task.FromResult(Fixtures.Response(AuthScenarios.Metadata));
            if (request.Headers.Authorization?.Scheme != "DPoP" || request.Headers.Authorization.Parameter != "bound-token"
                || issuedKey is null || !ValidProof(request, issuedKey, "bound-token", ids))
                return Task.FromResult(Fixtures.Response("{\"code\":\"unauthenticated\",\"correlationId\":\"11111111-1111-1111-1111-111111111111\"}", HttpStatusCode.Unauthorized));
            return Task.FromResult(Fixtures.Response(Fixtures.Connection(dpopBound: true, kind: "apiKey")));
        });
        using var client = AuthScenarios.ApiKey(key, api, token);
        await client.Connection.GetAsync(); await client.Connection.GetAsync(); Assert.Equal(1, token.Calls);
        using var http = new HttpClient(api); var target = new Uri(Fixtures.Binding.ApiBaseUri, "api/v1/connection");
        using var stolen = new HttpRequestMessage(HttpMethod.Get, target); stolen.Headers.Authorization = new("Bearer", "bound-token");
        using var response = await http.SendAsync(stolen); Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        using var missing = new HttpRequestMessage(HttpMethod.Get, target); missing.Headers.Authorization = new("DPoP", "bound-token");
        using var missingResponse = await http.SendAsync(missing); Assert.Equal(HttpStatusCode.Unauthorized, missingResponse.StatusCode);
        using var otherKey = CorfedoProofKey.CreateInMemory();
        using var wrong = new HttpRequestMessage(HttpMethod.Get, target); wrong.Headers.Authorization = new("DPoP", "bound-token");
        wrong.Headers.Add("DPoP", DpopProof.Create(otherKey, HttpMethod.Get, target, "bound-token"));
        using var wrongResponse = await http.SendAsync(wrong); Assert.Equal(HttpStatusCode.Unauthorized, wrongResponse.StatusCode);
    }

    [Fact]
    public async Task Refresh_uses_the_supplied_proof_key_and_retains_it_in_replacement_credentials()
    {
        using var key = CorfedoProofKey.CreateInMemory();
        var session = new CorfedoCredentials { Binding = Fixtures.Binding, AccessToken = "expired", RefreshToken = "refresh",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1), ProofKey = key };
        var token = new ScriptedHandler((request, _) =>
        {
            Assert.True(ValidProof(request, key.PublicJwk, null, new()));
            return Task.FromResult(Fixtures.Response("{\"access_token\":\"replacement\",\"refresh_token\":\"next\",\"expires_in\":3600,\"token_type\":\"DPoP\"}"));
        });
        var replacement = await CorfedoAuthentication.RefreshCoreAsync(session, null, token, AuthScenarios.Configuration(), default);
        Assert.Same(key, replacement.ProofKey); Assert.Equal("next", replacement.RefreshToken);
        var api = new ScriptedHandler((request, _) =>
        {
            Assert.Equal("DPoP", request.Headers.Authorization!.Scheme);
            Assert.True(ValidProof(request, key.PublicJwk, "replacement", new()));
            return Task.FromResult(Fixtures.Response(Fixtures.Connection(dpopBound: true)));
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new SessionCredential(replacement, new(), handler: api), new(), api);
        await client.Connection.GetAsync(); Assert.Equal(2, api.Calls);
    }
    [Fact]
    public async Task A_dpop_response_without_a_supplied_proof_key_is_rejected()
    {
        var token = new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response("{\"access_token\":\"bound\",\"refresh_token\":\"next\",\"expires_in\":3600,\"token_type\":\"DPoP\"}")));
        var session = new CorfedoCredentials { Binding = Fixtures.Binding, AccessToken = "old", RefreshToken = "refresh", ExpiresAt = DateTimeOffset.UtcNow };
        var failure = await Assert.ThrowsAsync<CorfedoClientException>(() => CorfedoAuthentication.RefreshCoreAsync(session, null, token, AuthScenarios.Configuration(), default));
        Assert.Equal(CorfedoFailure.ProtocolIncompatible, failure.Failure);
    }
    private static bool ValidProof(HttpRequestMessage request, JsonWebKey key, string? token, HashSet<string> ids)
    {
        if (!request.Headers.TryGetValues("DPoP", out var proofs)) return false;
        var value = proofs.Single(); var parts = value.Split('.');
        using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[0]));
        using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[1]));
        var h = header.RootElement; var p = payload.RootElement; var sent = h.GetProperty("jwk");
        if (h.GetProperty("typ").GetString() != "dpop+jwt" || h.GetProperty("alg").GetString() != "ES256" || sent.TryGetProperty("d", out _)
            || sent.GetProperty("x").GetString() != key.X || sent.GetProperty("y").GetString() != key.Y
            || p.GetProperty("htm").GetString() != request.Method.Method || p.GetProperty("htu").GetString() != request.RequestUri!.GetLeftPart(UriPartial.Path)
            || !ids.Add(p.GetProperty("jti").GetString()!) || Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - p.GetProperty("iat").GetInt64()) > 60) return false;
        if (token is null ? p.TryGetProperty("ath", out _) : p.GetProperty("ath").GetString() != Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(token)))) return false;
        using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256,
            Q = new() { X = Base64UrlEncoder.DecodeBytes(key.X), Y = Base64UrlEncoder.DecodeBytes(key.Y) } });
        return verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64UrlEncoder.DecodeBytes(parts[2]), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    }
}
