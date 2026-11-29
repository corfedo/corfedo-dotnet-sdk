using System.Net;
using System.Security.Cryptography;
using Corfedo.Client.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Client;
using OpenIddict.Client.SystemNetHttp;
using OpenIddict.Client.SystemIntegration;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace Corfedo.Client.Authentication;

internal sealed record TokenSet(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt)
{
    internal CorfedoProofKey? ProofKey { get; init; }
    public override string ToString() => "[credentials redacted]";
}

internal sealed class OAuthClient : IDisposable, IAsyncDisposable
{
    private readonly ServiceProvider provider;
    private readonly OpenIddictClientService service;
    private readonly string resource;
    private readonly List<string> scopes;
    private readonly CorfedoProofKey? proofKey;
    private OpenIddictClientSystemIntegrationHttpListener? listener;

    internal OAuthClient(string issuer, string clientId, string resource, IReadOnlyList<string> scopes,
        SigningCredentials? signing = null, HttpMessageHandler? testingHandler = null,
        OpenIddict.Abstractions.OpenIddictConfiguration? testingConfiguration = null,
        Uri? redirectUri = null,
        Func<OpenIddict.Client.OpenIddictClientEvents.ApplyAuthorizationRequestContext, ValueTask>? testingBrowser = null, CorfedoProofKey? proofKey = null,
        bool openBrowser = true, Action<BrowserSignIn>? browserSignInStarted = null)
    {
        this.proofKey = proofKey;
        this.resource = resource;
        this.scopes = scopes.ToList();
        var registration = new OpenIddictClientRegistration
        {
            RegistrationId = "corfedo", Issuer = new(issuer), ClientId = clientId,
            Configuration = testingConfiguration, RedirectUri = redirectUri
        };
        if (signing is not null)
        {
            registration.SigningCredentials.Add(signing);
            registration.ClientAuthenticationMethods.Add(ClientAuthenticationMethods.PrivateKeyJwt);
        }
        else registration.ClientAuthenticationMethods.Add(ClientAuthenticationMethods.None);
        var services = new ServiceCollection();
        if (redirectUri is not null)
        {
            services.AddSingleton<BrowserLifetime>();
            // The browser flow's state token is a short reference to an entry held here; the provider discards it with the sign-in.
            services.AddSingleton<SignInStateStore>();
            services.AddSingleton<OpenIddict.Abstractions.IOpenIddictTokenManager>(p => p.GetRequiredService<SignInStateStore>());
            services.AddSingleton<IHostEnvironment>(p => p.GetRequiredService<BrowserLifetime>());
            services.AddSingleton<IHostApplicationLifetime>(p => p.GetRequiredService<BrowserLifetime>());
        }
        services.AddOpenIddict().AddClient(options =>
        {
            options.AllowClientCredentialsFlow().AllowRefreshTokenFlow()
                .SetClientAssertionLifetime(TimeSpan.FromSeconds(60)).AddRegistration(registration);
            // Only state tokens are stored, and only the browser flow creates them.
            if (redirectUri is null) options.DisableTokenStorage();
            if (proofKey is not null)
            {
                options.AddEventHandler<OpenIddictClientEvents.PrepareTokenRequestContext>(handler => handler
                    .UseInlineHandler(context =>
                    {
                        var request = context.Transaction.GetHttpRequestMessage()
                            ?? throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "tokenRequest");
                        request.Headers.Add("DPoP", DpopProof.Create(proofKey, HttpMethod.Post, context.RemoteUri!));
                        return ValueTask.CompletedTask;
                    }).SetOrder(OpenIddictClientSystemNetHttpHandlers.AttachHttpParameters<OpenIddictClientEvents.PrepareTokenRequestContext>.Descriptor.Order + 100));
            }
            options.AddEventHandler<OpenIddictClientEvents.HandleTokenResponseContext>(handler => handler
                .UseInlineHandler(context =>
                {
                    var expected = proofKey is null ? "Bearer" : "DPoP";
                    if (string.IsNullOrEmpty(context.Response.Error) && !string.Equals(context.Response.TokenType, expected, StringComparison.OrdinalIgnoreCase))
                        throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "tokenResponse");
                    return ValueTask.CompletedTask;
                }).SetOrder(OpenIddictClientHandlers.Exchange.HandleErrorResponse.Descriptor.Order + 100));
            if (redirectUri is not null)
            {
                options.AllowAuthorizationCodeFlow().SetRedirectionEndpointUris(redirectUri)
                    .AddSigningKey(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)))
                    .AddEncryptionKey(new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32)));
                options.UseSystemIntegration(integration => integration.UseSystemBrowser()
                    .EnableEmbeddedWebServer().DisablePipeServer().DisableActivationHandling()
                    .DisableActivationRedirection().SetAuthenticationTimeout(TimeSpan.FromMinutes(5)));
                if (testingBrowser is not null)
                    options.AddEventHandler<OpenIddictClientEvents.ApplyAuthorizationRequestContext>(handler => handler
                        .UseInlineHandler(testingBrowser).SetOrder(OpenIddictClientSystemIntegrationHandlers.Authentication.LaunchSystemBrowser.Descriptor.Order - 100));
                // Runs before OpenIddict's own launcher and handles the request, so a browser that cannot start leaves sign-in
                // waiting for a callback the caller completes instead of failing it.
                options.AddEventHandler<OpenIddictClientEvents.ApplyAuthorizationRequestContext>(handler => handler
                    .UseInlineHandler(context => StartBrowserAsync(context, openBrowser, browserSignInStarted))
                    .SetOrder(OpenIddictClientSystemIntegrationHandlers.Authentication.LaunchSystemBrowser.Descriptor.Order - 50));
            }
            options.UseSystemNetHttp(http =>
            {
                http.Configure(o => { o.HttpErrorPolicy = null; o.HttpResiliencePipeline = null; });
                http.ConfigureHttpClient(client =>
                {
                    client.Timeout = Timeout.InfiniteTimeSpan;
                    client.MaxResponseContentBufferSize = 256 * 1024;
                });
                http.ConfigureHttpClientHandler(handler =>
                {
                    handler.AllowAutoRedirect = false;
                    handler.UseCookies = false;
                    handler.AutomaticDecompression = DecompressionMethods.None;
                    handler.MaxResponseHeadersLength = 32;
                });
            });
        });
        services.AddSingleton<IPostConfigureOptions<HttpClientFactoryOptions>>(
            new OAuthHttpPolicy(new Uri(issuer), testingHandler));
        provider = services.BuildServiceProvider();
        service = provider.GetRequiredService<OpenIddictClientService>();
    }

    private static async ValueTask StartBrowserAsync(OpenIddictClientEvents.ApplyAuthorizationRequestContext context, bool openBrowser,
        Action<BrowserSignIn>? started)
    {
        var query = string.Join('&', context.Request.GetParameters().SelectMany(parameter => ((Microsoft.Extensions.Primitives.StringValues)parameter.Value)
            .Select(value => Uri.EscapeDataString(parameter.Key) + "=" + Uri.EscapeDataString(value ?? ""))));
        var endpoint = new Uri(context.AuthorizationEndpoint, UriKind.Absolute);
        var authorization = new Uri(endpoint.AbsoluteUri + (endpoint.Query.Length == 0 ? "?" : "&") + query);
        var opened = false;
        if (openBrowser)
        {
            try
            {
                await new OpenIddictClientSystemIntegrationHandlers.Authentication.LaunchSystemBrowser().HandleAsync(context).ConfigureAwait(false);
                opened = context.IsRequestHandled;
            }
            catch (InvalidOperationException) { }
        }
        context.HandleRequest();
        started?.Invoke(new(authorization, new Uri(context.Request.RedirectUri!, UriKind.Absolute), context.Request.State!, opened));
    }

    /// <summary>The browser flow's in-memory sign-in state; null for other flows.</summary>
    internal SignInStateStore? SignInState => provider.GetService<SignInStateStore>();

    internal async Task<TokenSet> SignInAsync(CancellationToken ct)
    {
        var addresses = await Dns.GetHostAddressesAsync("localhost", ct).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(address => !IPAddress.IsLoopback(address)))
            throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "loopbackCallback");
        listener = provider.GetRequiredService<OpenIddictClientSystemIntegrationHttpListener>();
        await listener.StartAsync(ct).ConfigureAwait(false);
        try
        {
            var challenge = await service.ChallengeInteractivelyAsync(new()
            {
                RegistrationId = "corfedo", Resources = [resource], Scopes = scopes, CancellationToken = ct,
                GrantType = GrantTypes.AuthorizationCode, ResponseType = ResponseTypes.Code,
                CodeChallengeMethod = CodeChallengeMethods.Sha256
            }).ConfigureAwait(false);
            var result = await service.AuthenticateInteractivelyAsync(new()
            {
                Nonce = challenge.Nonce, CancellationToken = ct,
                AdditionalTokenRequestParameters = new() { [Parameters.Resource] = resource }
            }).ConfigureAwait(false);
            if (string.IsNullOrEmpty(result.RefreshToken))
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "signIn");
            return Tokens(result.BackchannelAccessToken!, result.RefreshToken, result.BackchannelAccessTokenExpirationDate);
        }
        catch (OpenIddict.Abstractions.OpenIddictExceptions.ProtocolException error)
        { ct.ThrowIfCancellationRequested(); throw ProtocolFailure(error, "signIn"); }
        catch (HttpRequestException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "signIn"); }
        catch (IOException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "signIn"); }
    }

    internal async Task<TokenSet> AcquireApiKeyAsync(CancellationToken ct)
    {
        try
        {
            var result = await service.AuthenticateWithClientCredentialsAsync(new()
            {
                RegistrationId = "corfedo", Resources = [resource], Scopes = scopes, CancellationToken = ct
            }).ConfigureAwait(false);
            if (result.RefreshToken is not null) throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "authenticateApiKey");
            return Tokens(result.AccessToken, null, result.AccessTokenExpirationDate);
        }
        catch (OpenIddict.Abstractions.OpenIddictExceptions.ProtocolException error)
        { ct.ThrowIfCancellationRequested(); throw ProtocolFailure(error, "authenticateApiKey"); }
        catch (HttpRequestException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "authenticateApiKey"); }
        catch (IOException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "authenticateApiKey"); }
    }

    internal async Task<TokenSet> RefreshAsync(string token, CancellationToken ct)
    {
        try
        {
            var result = await service.AuthenticateWithRefreshTokenAsync(new()
            {
                RegistrationId = "corfedo", Resources = [resource], RefreshToken = token,
                DisableUserInfo = true, CancellationToken = ct
            }).ConfigureAwait(false);
            if (string.IsNullOrEmpty(result.RefreshToken))
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "refresh");
            return Tokens(result.AccessToken, result.RefreshToken, result.AccessTokenExpirationDate);
        }
        catch (OpenIddict.Abstractions.OpenIddictExceptions.ProtocolException error)
        { ct.ThrowIfCancellationRequested(); throw ProtocolFailure(error, "refresh"); }
        catch (HttpRequestException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "refresh"); }
        catch (IOException) { throw new CorfedoClientException(CorfedoFailure.TransportFailure, "refresh"); }
    }

    private TokenSet Tokens(string access, string? refresh, DateTimeOffset? expires)
    {
        if (string.IsNullOrEmpty(access) || expires is null || expires <= DateTimeOffset.UtcNow)
            throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "tokenResponse");
        return new(access, refresh, expires.Value) { ProofKey = proofKey };
    }

    private static CorfedoClientException ProtocolFailure(OpenIddict.Abstractions.OpenIddictExceptions.ProtocolException error, string operation)
        => new(error.Error switch
        {
            Errors.InvalidGrant => CorfedoFailure.ReauthorizationRequired,
            Errors.ServerError or Errors.TemporarilyUnavailable => CorfedoFailure.ServiceUnavailable,
            Errors.AccessDenied => CorfedoFailure.AccessDenied,
            Errors.InvalidClient or Errors.UnauthorizedClient => CorfedoFailure.AuthenticationRequired,
            Errors.InvalidScope or Errors.InvalidTarget => CorfedoFailure.InvalidRequest,
            _ => CorfedoFailure.ProtocolIncompatible
        }, operation);

    public void Dispose() => provider.Dispose();

    public async ValueTask DisposeAsync()
    {
        if (listener is not null)
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await listener.StopAsync(stop.Token).ConfigureAwait(false);
        }
        await provider.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class OAuthHttpPolicy(Uri issuer, HttpMessageHandler? testingHandler)
        : IPostConfigureOptions<HttpClientFactoryOptions>
    {
        public void PostConfigure(string? name, HttpClientFactoryOptions options)
        {
            if (name?.StartsWith(typeof(OpenIddictClientSystemNetHttpOptions).Assembly.GetName().Name!, StringComparison.Ordinal) != true) return;
            options.HttpMessageHandlerBuilderActions.Add(builder =>
            {
                if (testingHandler is not null) builder.PrimaryHandler = testingHandler;
                builder.AdditionalHandlers.Insert(0, new BoundOAuthResponse(issuer));
            });
        }
    }

    // OpenIddict's desktop integration needs these host abstractions; this owns only one sign-in transaction.
    private sealed class BrowserLifetime : IHostEnvironment, IHostApplicationLifetime, IDisposable
    {
        private readonly CancellationTokenSource stopping = new();
        private int disposed;
        public string EnvironmentName { get; set; } = Environments.Production;
        public string ApplicationName { get; set; } = "Corfedo.Client";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public CancellationToken ApplicationStarted => new(canceled: true);
        public CancellationToken ApplicationStopping => stopping.Token;
        public CancellationToken ApplicationStopped => stopping.Token;
        public void StopApplication() => stopping.Cancel();
        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0) return;
            stopping.Cancel(); stopping.Dispose();
        }
    }

    private sealed class BoundOAuthResponse(Uri issuer) : DelegatingHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var target = request.RequestUri!;
            if (target.Scheme != Uri.UriSchemeHttps || target.Authority != issuer.Authority
                || target.UserInfo.Length != 0 || target.Fragment.Length != 0)
                throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "oauthEndpoint");
            var response = await base.SendAsync(request, ct).ConfigureAwait(false);
            try
            {
                if ((int)response.StatusCode is >= 300 and < 400 || response.Content.Headers.ContentEncoding.Count != 0)
                    throw new CorfedoClientException(CorfedoFailure.ProtocolIncompatible, "oauthResponse");
                var bytes = await BoundedBody.ReadAsync(response.Content, 256 * 1024, "oauthResponse", ct).ConfigureAwait(false);
                var buffered = new ByteArrayContent(bytes);
                foreach (var header in response.Content.Headers) buffered.Headers.TryAddWithoutValidation(header.Key, header.Value);
                response.Content.Dispose();
                response.Content = buffered;
                return response;
            }
            catch { response.Dispose(); throw; }
        }
    }
}
