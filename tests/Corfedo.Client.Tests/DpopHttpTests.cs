using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Corfedo.Client.Authentication;
using Microsoft.IdentityModel.Tokens;
using Xunit;

namespace Corfedo.Client.Tests;

[Trait("Category", "Integration")]
public sealed class DpopHttpTests
{
    [Fact]
    public async Task A_bound_session_crosses_https_but_a_copied_token_is_rejected()
    {
        using var signing = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", signing, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddMinutes(5));
        using var proofKey = CorfedoProofKey.CreateInMemory();
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var origin = new Uri($"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/");
        var binding = Fixtures.Binding with { ApiBaseUri = origin, Resource = origin.AbsoluteUri };
        var info = JsonNode.Parse(Fixtures.Connection(dpopBound: true))!; info["resource"] = binding.Resource;
        var accepted = 0; var rejected = 0; var ids = new HashSet<string>();
        var peer = ServeAsync();
        try
        {
            var credentials = new CorfedoCredentials { Binding = binding, AccessToken = "bound-token", ProofKey = proofKey,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) };
            using var sdk = new CorfedoClient(origin, new SessionCredential(credentials, new(), handler: Handler()), new(), Handler());
            await sdk.Connection.GetAsync(limit.Token);
            using var copied = new HttpClient(Handler());
            foreach (var scheme in new[] { "Bearer", "DPoP" })
            {
                using var message = new HttpRequestMessage(HttpMethod.Get, new Uri(origin, "api/v1/connection"));
                message.Headers.Authorization = new(scheme, "bound-token");
                using var response = await copied.SendAsync(message, limit.Token);
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            }
            await peer;
            Assert.Equal(2, accepted); Assert.Equal(2, rejected);
        }
        finally { limit.Cancel(); listener.Stop(); try { await peer; } catch (OperationCanceledException) { } }

        SocketsHttpHandler Handler() => new() { SslOptions = new()
        { RemoteCertificateValidationCallback = (_, sent, _, _) => sent is not null && sent.GetCertHashString() == certificate.GetCertHashString() } };

        async Task ServeAsync()
        {
            for (var i = 0; i < 4; i++)
            {
                using var socket = await listener.AcceptTcpClientAsync(limit.Token);
                await using var stream = new SslStream(socket.GetStream());
                await stream.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = certificate }, limit.Token);
                using var reader = new StreamReader(stream, Encoding.ASCII, false, leaveOpen: true);
                var line = await reader.ReadLineAsync(limit.Token) ?? throw new IOException("Missing request.");
                var target = line.Split(' '); var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                while (await reader.ReadLineAsync(limit.Token) is { Length: > 0 } header)
                {
                    var colon = header.IndexOf(':'); headers.Add(header[..colon], header[(colon + 1)..].Trim());
                }
                var valid = headers.GetValueOrDefault("Authorization") == "DPoP bound-token"
                    && headers.TryGetValue("DPoP", out var proof) && ValidProof(proof, target[0], new Uri(origin, target[1]));
                if (valid) accepted++; else rejected++;
                var body = Encoding.UTF8.GetBytes(valid ? info.ToJsonString() : "{\"code\":\"unauthenticated\"}");
                var prefix = Encoding.ASCII.GetBytes($"HTTP/1.1 {(valid ? "200 OK" : "401 Unauthorized")}\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                await stream.WriteAsync(prefix, limit.Token); await stream.WriteAsync(body, limit.Token);
            }
        }
        bool ValidProof(string value, string method, Uri uri)
        {
            var parts = value.Split('.'); Assert.Equal(3, parts.Length);
            using var header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[0]));
            using var claims = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[1]));
            var h = header.RootElement; var p = claims.RootElement; var jwk = h.GetProperty("jwk");
            Assert.Equal("dpop+jwt", h.GetProperty("typ").GetString()); Assert.Equal("ES256", h.GetProperty("alg").GetString());
            Assert.False(jwk.TryGetProperty("d", out _));
            Assert.Equal(proofKey.PublicJwk.X, jwk.GetProperty("x").GetString()); Assert.Equal(proofKey.PublicJwk.Y, jwk.GetProperty("y").GetString());
            Assert.Equal(method, p.GetProperty("htm").GetString()); Assert.Equal(uri.GetLeftPart(UriPartial.Path), p.GetProperty("htu").GetString());
            Assert.Equal(Base64UrlEncoder.Encode(SHA256.HashData("bound-token"u8)), p.GetProperty("ath").GetString());
            Assert.True(ids.Add(p.GetProperty("jti").GetString()!));
            using var verifier = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256,
                Q = new() { X = Base64UrlEncoder.DecodeBytes(proofKey.PublicJwk.X), Y = Base64UrlEncoder.DecodeBytes(proofKey.PublicJwk.Y) } });
            return verifier.VerifyData(Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]), Base64UrlEncoder.DecodeBytes(parts[2]),
                HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
    }
}
