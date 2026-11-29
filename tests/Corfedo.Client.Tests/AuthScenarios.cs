using System.Net;
using System.Security.Cryptography;
using Corfedo.Client;
using Corfedo.Client.Authentication;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Corfedo.Client.Tests;

internal static class AuthScenarios
{
    internal static OpenIddictConfiguration Configuration()
    {
        var configuration = new OpenIddictConfiguration
        {
            Issuer = new(Fixtures.Binding.Issuer), TokenEndpoint = new("https://acme.corfedo.example/connect/token"),
            AuthorizationEndpoint = new("https://acme.corfedo.example/connect/authorize"), AuthorizationResponseIssParameterSupported = true
        };
        configuration.GrantTypesSupported.UnionWith([GrantTypes.ClientCredentials, GrantTypes.AuthorizationCode, GrantTypes.RefreshToken]);
        configuration.TokenEndpointAuthMethodsSupported.UnionWith([ClientAuthenticationMethods.PrivateKeyJwt, ClientAuthenticationMethods.None]);
        configuration.ResponseTypesSupported.Add(ResponseTypes.Code);
        configuration.CodeChallengeMethodsSupported.Add(CodeChallengeMethods.Sha256);
        return configuration;
    }

    internal static string ApiKeyJson(SecurityKey key)
    {
        var jwk = JsonWebKeyConverter.ConvertFromSecurityKey(key);
        var members = jwk.Kty == "EC"
            ? $"\"crv\":\"{jwk.Crv}\",\"x\":\"{jwk.X}\",\"y\":\"{jwk.Y}\",\"d\":\"{jwk.D}\""
            : $"\"n\":\"{jwk.N}\",\"e\":\"{jwk.E}\",\"d\":\"{jwk.D}\",\"p\":\"{jwk.P}\",\"q\":\"{jwk.Q}\",\"dp\":\"{jwk.DP}\",\"dq\":\"{jwk.DQ}\",\"qi\":\"{jwk.QI}\"";
        var kid = jwk.Kty == "EC" ? DpopProof.Thumbprint(jwk.X, jwk.Y) : "unsupported";
        return $$$"""{"type":"corfedo_api_key","apiBaseUri":"{{{Fixtures.Binding.ApiBaseUri}}}","clientId":"{{{Fixtures.Binding.ClientId}}}","clientConnectionId":"{{{Fixtures.Binding.ClientConnectionId}}}","tenantId":"{{{Fixtures.Binding.TenantId}}}","actorId":"{{{Fixtures.Binding.ActorId}}}","key":{"kty":"{{{jwk.Kty}}}","kid":"{{{kid}}}",{{{members}}}}}""";
    }

    internal static string Metadata => $$"""{"issuer":"{{Fixtures.Binding.Issuer}}","resource":"{{Fixtures.Binding.Resource}}"}""";

    internal static CorfedoClient ApiKey(CorfedoApiKey key, HttpMessageHandler api, HttpMessageHandler oauth,
        CorfedoClientOptions? options = null, OpenIddictConfiguration? configuration = null) => new(Fixtures.Binding.ApiBaseUri,
            new ApiKeyCredential(Fixtures.Binding.ApiBaseUri, key, options ?? new(), api, oauth, configuration ?? Configuration()), options ?? new(), api);

    internal static async Task ApiKeyAsync()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        foreach (var iteration in new[] { 1, 2 })
        {
            var algorithm = SecurityAlgorithms.EcdsaSha256;
            SecurityKey key = new ECDsaSecurityKey(ecdsa);
            var point = ecdsa.ExportParameters(false).Q;
            key.KeyId = DpopProof.Thumbprint(Base64UrlEncoder.Encode(point.X!), Base64UrlEncoder.Encode(point.Y!));
            var apiKey = CorfedoApiKey.FromJson(ApiKeyJson(key));
            var assertions = new HashSet<string>();
            var peer = new ScriptedHandler(async (request, ct) =>
            {
                var form = Form(await request.Content!.ReadAsStringAsync(ct));
                if (form["grant_type"] != "client_credentials" || form["resource"] != Fixtures.Binding.Resource
                    || form.ContainsKey("client_secret") || form.ContainsKey("scope")) throw new Exception("API-key contract mismatch.");
                var jwt = new JsonWebToken(form["client_assertion"]);
                if (jwt.Kid != key.KeyId || jwt.Typ != "client-authentication+jwt" || jwt.Alg != algorithm || jwt.Issuer != Fixtures.Binding.ClientId
                    || jwt.Subject != Fixtures.Binding.ClientId || !jwt.Audiences.SequenceEqual([Fixtures.Binding.Issuer])
                    || jwt.ValidTo - jwt.IssuedAt > TimeSpan.FromSeconds(60) || !assertions.Add(jwt.Id))
                    throw new Exception("Assertion contract mismatch.");
                var validation = await new JsonWebTokenHandler().ValidateTokenAsync(form["client_assertion"], new TokenValidationParameters
                {
                    IssuerSigningKey = key, ValidIssuer = Fixtures.Binding.ClientId,
                    ValidAudience = Fixtures.Binding.Issuer, ValidAlgorithms = [algorithm], ValidTypes = ["client-authentication+jwt"]
                });
                if (!validation.IsValid) throw new Exception("Assertion signature failed.");
                return Fixtures.Response("{\"access_token\":\"opaque-api-key\",\"expires_in\":3600,\"token_type\":\"DPoP\"}");
            });
            for (var count = 0; count < 2; count++)
            {
                var api = new ScriptedHandler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath.EndsWith("/authentication", StringComparison.Ordinal)
                    ? Fixtures.Response(Metadata) : Fixtures.Response(Fixtures.Connection(dpopBound: true, kind: "apiKey"))));
                using var client = ApiKey(apiKey, api, peer);
                if (api.Calls != 0) throw new Exception("Constructor performed I/O.");
                var info = await client.Connection.GetAsync();
                if (!Fixtures.Binding.Matches(info) || api.Calls != 3) throw new Exception("API-key bootstrap failed.");
                await client.Connection.GetAsync();
                if (api.Calls != 4) throw new Exception("Token was not reused.");
            }
            if (assertions.Count != 2) throw new Exception("Assertion reuse.");
        }
    }

    internal static async Task ApiKeyRenewalAsync()
    {
        using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var key = CorfedoApiKey.FromJson(ApiKeyJson(new ECDsaSecurityKey(signing)));
        foreach (var mismatch in new[] { false, true })
        {
            var assertions = new HashSet<string>();
            var peer = new ScriptedHandler(async (request, ct) =>
            {
                var form = Form(await request.Content!.ReadAsStringAsync(ct));
                if (!assertions.Add(new JsonWebToken(form["client_assertion"]).Id)) throw new Exception("Assertion reuse.");
                return Fixtures.Response("{\"access_token\":\"renewed-api-key\",\"expires_in\":1,\"token_type\":\"DPoP\"}");
            });
            var inspections = 0;
            var discoveries = 0;
            var api = new ScriptedHandler((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/authentication", StringComparison.Ordinal)) { discoveries++; return Task.FromResult(Fixtures.Response(Metadata)); }
                if (path.EndsWith("/connection", StringComparison.Ordinal))
                    return Task.FromResult(Fixtures.Response(Fixtures.Connection(++inspections > 1 && mismatch
                        ? Fixtures.Binding with { ClientConnectionId = Guid.NewGuid() } : Fixtures.Binding, dpopBound: true, kind: "apiKey")));
                return Task.FromResult(Fixtures.Response("{\"repositories\":[]}"));
            });
            using var client = ApiKey(key, api, peer);
            await client.Repositories.ListAsync();
            if (mismatch)
            {
                try { await client.Repositories.ListAsync(); throw new Exception("Changed connection accepted."); }
                catch (CorfedoClientException error) when (error.Failure == CorfedoFailure.ConnectionMismatch) { }
                try { await client.Repositories.ListAsync(); throw new Exception("Quarantined client accepted."); }
                catch (CorfedoClientException error) when (error.Failure == CorfedoFailure.ReauthorizationRequired) { }
            }
            else await client.Repositories.ListAsync();
            if (assertions.Count != 2 || inspections != 2 || discoveries != 1) throw new Exception("Service renewal failed.");
        }
    }

    // The browser flow's state is a random reference to the in-memory sign-in state, as in the other SDKs.
    private const int MaximumStateLength = 64;

    internal static async Task HumanAsync(bool discover = false, Guid? expectedTenant = null, bool pasted = false)
    {
        string? challenge = null;
        // Discovery leaves the client to the SDK default; the explicit case is a consumer override.
        var binding = discover ? Fixtures.Binding with { ClientId = HumanAuthenticationOptions.DefaultClientId } : Fixtures.Binding;
        var peer = new ScriptedHandler(async (request, ct) =>
        {
            var proof = new JsonWebToken(request.Headers.GetValues("DPoP").Single());
            using var proofHeader = System.Text.Json.JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(proof.EncodedHeader));
            var proofKey = new JsonWebKey(proofHeader.RootElement.GetProperty("jwk").GetRawText());
            var verifiedProof = await new JsonWebTokenHandler().ValidateTokenAsync(proof.EncodedToken, new TokenValidationParameters
            {
                IssuerSigningKey = proofKey, ValidAlgorithms = ["ES256"], ValidTypes = ["dpop+jwt"],
                ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = false, RequireExpirationTime = false
            });
            if (!verifiedProof.IsValid || proof.GetClaim("htm").Value != "POST" || proof.GetClaim("htu").Value != request.RequestUri!.GetLeftPart(UriPartial.Path)
                || proof.Claims.Any(x => x.Type == "ath")) throw new Exception("Code-exchange proof contract mismatch.");
            var form = Form(await request.Content!.ReadAsStringAsync(ct));
            var hash = Convert.ToBase64String(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(form["code_verifier"])))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            if (form["grant_type"] != "authorization_code" || form["resource"] != Fixtures.Binding.Resource || form["client_id"] != binding.ClientId
                || hash != challenge || new Uri(form["redirect_uri"]).Port is < 49152 or > 65535
                || form.ContainsKey("client_secret")) throw new Exception("Human token contract mismatch.");
            return Fixtures.Response("{\"access_token\":\"opaque-human\",\"refresh_token\":\"synthetic-refresh\",\"expires_in\":3600,\"token_type\":\"DPoP\"}");
        });
        var options = new HumanAuthenticationOptions
        {
            ApiBaseUri = Fixtures.Binding.ApiBaseUri, ClientId = Fixtures.Binding.ClientId, TenantId = Fixtures.Binding.TenantId
        };
        if (discover) options = new() { ApiBaseUri = Fixtures.Binding.ApiBaseUri, TenantId = expectedTenant };
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        Task? pastedCallback = null;
        // A browser on another machine: the caller presents the address and completes sign-in with the callback address.
        if (pasted) options = options with
        {
            OpenBrowser = false,
            BrowserSignInStarted = signIn => pastedCallback = Task.Run(async () =>
            {
                var query = Form(signIn.AuthorizationUri.Query.TrimStart('?'));
                if (signIn.BrowserOpened || query["client_id"] != binding.ClientId || query["code_challenge_method"] != "S256"
                    || query["state"].Length > MaximumStateLength)
                    throw new Exception("Authorization address contract mismatch.");
                challenge = query["code_challenge"];
                var redirect = new Uri(query["redirect_uri"]);
                var parameters = "?code=synthetic-code&state=" + Uri.EscapeDataString(query["state"]) + "&iss=" + Uri.EscapeDataString(Fixtures.Binding.Issuer);
                foreach (var foreign in new[] { new Uri(redirect, "/elsewhere" + parameters), new Uri($"http://localhost:{(redirect.Port == 65535 ? 65534 : redirect.Port + 1)}{redirect.AbsolutePath}{parameters}"),
                    new Uri("https://localhost:" + redirect.Port + redirect.AbsolutePath + parameters), redirect,
                    new Uri(redirect + "?code=synthetic-code&state=forged&iss=" + Uri.EscapeDataString(Fixtures.Binding.Issuer)),
                    new Uri(redirect + "?code=synthetic-code&iss=" + Uri.EscapeDataString(Fixtures.Binding.Issuer)),
                    new Uri(redirect + parameters + "&state=forged") })
                {
                    try { await signIn.CompleteAsync(foreign, deadline.Token); throw new Exception("A foreign callback address was accepted."); }
                    catch (ArgumentException) { }
                }
                await signIn.CompleteAsync(new Uri(redirect + parameters), deadline.Token);
            })
        };
        var credentials = await CorfedoAuthentication.SignInCoreAsync(options, null, peer,
            new ScriptedHandler((request, _) => Task.FromResult(Fixtures.Response(
                request.RequestUri!.AbsolutePath.EndsWith("/authentication", StringComparison.Ordinal)
                    ? System.Text.Encoding.UTF8.GetBytes("{\"issuer\":\"" + Fixtures.Binding.Issuer + "\",\"resource\":\"" + Fixtures.Binding.Resource + "\"}")
                    : Fixtures.Connection(binding, dpopBound: true)))), Configuration(), pasted ? null : async context =>
            {
                if (context.Request.CodeChallengeMethod != "S256" || context.Request.ClientId != binding.ClientId || !context.Request.GetResources().SequenceEqual([Fixtures.Binding.Resource])
                    || context.Request.Scope!.Contains("openid", StringComparison.Ordinal) || context.Request.State!.Length > MaximumStateLength)
                    throw new Exception("Authorization contract mismatch.");

                challenge = context.Request.CodeChallenge;
                using var http = new HttpClient();
                var callback = context.Request.RedirectUri + "?code=synthetic-code&state=" + Uri.EscapeDataString(context.Request.State!)
                    + "&iss=" + Uri.EscapeDataString(Fixtures.Binding.Issuer);
                using var response = await http.GetAsync(callback, deadline.Token);
                if (response.StatusCode != HttpStatusCode.OK) throw new Exception("Loopback callback failed.");
                context.HandleRequest();
            }, deadline.Token);
        if (pasted) await (pastedCallback ?? throw new Exception("Sign-in did not report its authorization address."));
        if (credentials.Binding != binding || credentials.AccessToken != "opaque-human"
            || credentials.RefreshToken != "synthetic-refresh")
            throw new Exception("Human credential acquisition failed.");
        credentials.ProofKey?.Dispose();
    }

    /// <summary>The sign-in state is held in memory during the sign-in only, whether it is completed or denied.</summary>
    internal static async Task HumanStateAsync(bool denied)
    {
        var peer = new ScriptedHandler((_, _) => denied ? throw new Exception("A denied sign-in requested tokens.")
            : Task.FromResult(Fixtures.Response("{\"access_token\":\"opaque-human\",\"refresh_token\":\"synthetic-refresh\",\"expires_in\":3600,\"token_type\":\"Bearer\"}")));
        SignInStateStore? store = null;
        await using (var oauth = new OAuthClient(Fixtures.Binding.Issuer, Fixtures.Binding.ClientId, Fixtures.Binding.Resource,
            ["corfedo:repositories:code:read", "offline_access"], testingHandler: peer, testingConfiguration: Configuration(),
            redirectUri: new("http://localhost/corfedo/callback"), testingBrowser: async context =>
            {
                if (store is not { Count: 1 } || context.Request.State!.Length > MaximumStateLength)
                    throw new Exception("The sign-in state was not a short reference to an in-memory entry.");
                using var http = new HttpClient();
                using var response = await http.GetAsync(context.Request.RedirectUri + (denied ? "?error=access_denied" : "?code=synthetic-code")
                    + "&state=" + Uri.EscapeDataString(context.Request.State!) + "&iss=" + Uri.EscapeDataString(Fixtures.Binding.Issuer));
                context.HandleRequest();
            }))
        {
            store = oauth.SignInState;
            try
            {
                await oauth.SignInAsync(CancellationToken.None);
                if (denied) throw new Exception("A denied sign-in completed.");
            }
            catch (CorfedoClientException error) when (denied && error.Failure == CorfedoFailure.AccessDenied) { }
        }
        if (store is not { Count: 0 }) throw new Exception("The sign-in state outlived the sign-in.");
    }

    /// <summary>RFC 9207: a callback whose iss is another issuer's, or missing although the issuer advertises it, is rejected
    /// before any token request, and an error response from it is not reported as the issuer's error.</summary>
    internal static async Task ForeignIssuerAsync(string? iss, bool error)
    {
        var peer = new ScriptedHandler((_, _) => throw new Exception("A callback without the issuer's iss requested tokens."));
        await using var oauth = new OAuthClient(Fixtures.Binding.Issuer, Fixtures.Binding.ClientId, Fixtures.Binding.Resource,
            ["corfedo:repositories:code:read", "offline_access"], testingHandler: peer, testingConfiguration: Configuration(),
            redirectUri: new("http://localhost/corfedo/callback"), testingBrowser: async context =>
            {
                using var http = new HttpClient();
                using var response = await http.GetAsync(context.Request.RedirectUri + (error ? "?error=access_denied" : "?code=synthetic-code")
                    + "&state=" + Uri.EscapeDataString(context.Request.State!) + (iss is null ? "" : "&iss=" + Uri.EscapeDataString(iss)));
                context.HandleRequest();
            });
        try
        {
            await oauth.SignInAsync(CancellationToken.None);
            throw new Exception("A callback without the issuer's iss completed sign-in.");
        }
        catch (CorfedoClientException failure) when (failure.Failure == CorfedoFailure.ProtocolIncompatible) { }
    }

    internal static async Task InvalidClientIdAsync(string clientId)
    {
        var peer = new ScriptedHandler((_, _) => throw new Exception("Sign-in sent a request with an invalid client ID."));
        var options = new HumanAuthenticationOptions { ApiBaseUri = Fixtures.Binding.ApiBaseUri, ClientId = clientId };
        try
        {
            await CorfedoAuthentication.SignInCoreAsync(options, null, peer, peer, null,
                _ => throw new Exception("Sign-in opened a browser with an invalid client ID."), CancellationToken.None);
            throw new Exception("An invalid client ID was accepted.");
        }
        catch (ArgumentException) { }
        if (peer.Calls != 0) throw new Exception("Client ID validation ran after I/O.");
    }

    internal static async Task SuppliedAsync()
    {
        var supplied = new CorfedoCredentials
        {
            Binding = Fixtures.Binding,
            AccessToken = "consumer-token", ExpiresAt = DateTimeOffset.UtcNow.AddDays(1)
        };
        var peer = new ScriptedHandler((request, _) =>
        {
            if (request.Headers.Authorization?.Parameter != supplied.AccessToken)
                throw new Exception("Consumer token was not used.");
            return Task.FromResult(Fixtures.Response(Fixtures.Connection()));
        });
        var verified = await CorfedoAuthentication.VerifyCoreAsync(supplied, null, peer, default);
        if (verified.Binding != Fixtures.Binding || verified.ExpiresAt >= supplied.ExpiresAt || peer.Calls != 1)
            throw new Exception("Supplied credential binding/expiry failed.");
        foreach (var mismatch in new[]
        {
            Fixtures.Binding with { TenantId = Guid.NewGuid() }, Fixtures.Binding with { ActorId = Guid.NewGuid() },
            Fixtures.Binding with { ClientConnectionId = Guid.NewGuid() }, Fixtures.Binding with { ClientId = "another-client" },
            Fixtures.Binding with { Resource = "https://acme.corfedo.example/another-resource" }
        })
        {
            try
            {
                await CorfedoAuthentication.VerifyCoreAsync(supplied with { Binding = Fixtures.Binding }, null,
                    new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(Fixtures.Connection(mismatch)))), default);
                throw new Exception("Mismatched supplied credential was accepted.");
            }
            catch (CorfedoClientException error) when (error.Failure == CorfedoFailure.ConnectionMismatch) { }
        }
    }

    internal static async Task RefreshAsync()
    {
        var initial = new CorfedoCredentials
        {
            Binding = Fixtures.Binding, AccessToken = "expired-access", RefreshToken = "old-refresh",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        };
        var peer = new ScriptedHandler(async (request, ct) =>
        {
            var form = Form(await request.Content!.ReadAsStringAsync(ct));
            if (form["grant_type"] != "refresh_token" || form["refresh_token"] != initial.RefreshToken
                || form["resource"] != initial.Binding.Resource || form.ContainsKey("client_secret"))
                throw new Exception("Refresh contract mismatch.");
            return Fixtures.Response("{\"access_token\":\"replacement-access\",\"refresh_token\":\"replacement-refresh\",\"expires_in\":3600,\"token_type\":\"Bearer\"}");
        });
        var replacement = await CorfedoAuthentication.RefreshCoreAsync(initial, null, peer, Configuration(), default);
        if (replacement.Binding != initial.Binding || replacement.AccessToken != "replacement-access"
            || replacement.RefreshToken != "replacement-refresh" || peer.Calls != 1)
            throw new Exception("Replacement credentials were not returned to the consumer.");
        try
        {
            await CorfedoAuthentication.VerifyCoreAsync(replacement, null,
                new ScriptedHandler((_, _) => Task.FromResult(Fixtures.Response(Fixtures.Connection(
                    Fixtures.Binding with { ClientConnectionId = Guid.NewGuid() })))), default);
            throw new Exception("Refresh connection mismatch was accepted.");
        }
        catch (CorfedoClientException error) when (error.Failure == CorfedoFailure.ConnectionMismatch) { }
        if (replacement.RefreshToken != "replacement-refresh" || initial.RefreshToken != "old-refresh" || peer.Calls != 1)
            throw new Exception("Verification failure discarded or replayed replacement credentials.");
    }

    internal static async Task RefreshFailureAsync()
    {
        var initial = new CorfedoCredentials
        {
            Binding = Fixtures.Binding, AccessToken = "expired-access", RefreshToken = "old-refresh",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1)
        };
        foreach (var failure in new[] { System.Net.Http.HttpRequestError.NameResolutionError, System.Net.Http.HttpRequestError.ResponseEnded })
        {
            var peer = new ScriptedHandler((_, _) => throw new HttpRequestException(failure, "Synthetic transport failure."));
            try
            {
                await CorfedoAuthentication.RefreshCoreAsync(initial, null, peer, Configuration(), default);
                throw new Exception("Failed refresh was accepted.");
            }
            catch (CorfedoClientException error) when (error.Failure == CorfedoFailure.ServiceUnavailable) { }
            if (peer.Calls != 1 || initial.RefreshToken != "old-refresh") throw new Exception("Failed refresh was retried or modified credentials.");
        }
    }

    internal static Dictionary<string, string> Form(string form) => form.Split('&').Select(pair => pair.Split('=', 2))
        .ToDictionary(pair => Uri.UnescapeDataString(pair[0].Replace('+', ' ')), pair => Uri.UnescapeDataString(pair[1].Replace('+', ' ')));

}
