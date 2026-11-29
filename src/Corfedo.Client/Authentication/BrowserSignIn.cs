using System.Net;

namespace Corfedo.Client.Authentication;

/// <summary>A browser sign-in waiting for the authorization callback.</summary>
public sealed class BrowserSignIn
{
    private readonly Uri redirectUri;
    private readonly string state;

    internal BrowserSignIn(Uri authorizationUri, Uri redirectUri, string state, bool browserOpened)
    {
        AuthorizationUri = authorizationUri;
        this.redirectUri = redirectUri;
        this.state = state;
        BrowserOpened = browserOpened;
    }

    /// <summary>The address that starts sign-in in a browser.</summary>
    public Uri AuthorizationUri { get; }

    /// <summary>Whether the system browser was started. It is false when <see cref="HumanAuthenticationOptions.OpenBrowser"/> is
    /// false or no browser could be started.</summary>
    public bool BrowserOpened { get; }

    /// <summary>
    /// Completes sign-in with the localhost address the browser was sent to after authorization. Use it when the browser runs where
    /// the callback cannot reach this process, for example on another machine. The address must be this sign-in's callback with its
    /// port and carry this sign-in's <c>state</c>. Throws <see cref="ArgumentException"/> when the address does not complete this sign-in.
    /// </summary>
    public async Task CompleteAsync(Uri callbackUri, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callbackUri);
        if (!callbackUri.IsAbsoluteUri || callbackUri.Scheme != Uri.UriSchemeHttp || callbackUri.Host != redirectUri.Host
            || callbackUri.Port != redirectUri.Port || callbackUri.AbsolutePath != redirectUri.AbsolutePath
            || callbackUri.UserInfo.Length != 0 || callbackUri.Query.Length <= 1 || !HasState(callbackUri.Query))
            throw new ArgumentException("The address is not this sign-in's callback.", nameof(callbackUri));
        // Only the query comes from the caller; the request goes to this sign-in's own listener.
        var target = new Uri(redirectUri.GetLeftPart(UriPartial.Path) + callbackUri.Query);
        using var handler = new SocketsHttpHandler { UseProxy = false, AllowAutoRedirect = false, UseCookies = false };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
        using var response = await http.GetAsync(target, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new ArgumentException("The address does not complete this sign-in.", nameof(callbackUri));
    }

    // The listener answers a callback with an unknown state as handled, so a mismatch is rejected here instead of waiting for the timeout.
    private bool HasState(string query)
    {
        var matched = false;
        foreach (var parameter in query[1..].Split('&'))
        {
            var separator = parameter.IndexOf('=');
            if (separator < 0 || Uri.UnescapeDataString(parameter[..separator]) != "state") continue;
            if (matched || Uri.UnescapeDataString(parameter[(separator + 1)..]) != state) return false;
            matched = true;
        }
        return matched;
    }
}
