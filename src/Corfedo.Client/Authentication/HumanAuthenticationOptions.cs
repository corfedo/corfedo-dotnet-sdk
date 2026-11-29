using Corfedo.Client.Http;

namespace Corfedo.Client.Authentication;

public sealed record HumanAuthenticationOptions
{
    public required Uri ApiBaseUri { get; init; }
    public CorfedoProofKey? ProofKey { get; init; }
    /// <summary>Corfedo SDK's Client ID Metadata Document URL, the default public client.</summary>
    public const string DefaultClientId = "https://clients.corfedo.ai/sdk.json";
    /// <summary>OAuth client ID, normally a Client ID Metadata Document URL.</summary>
    public string ClientId { get; init; } = DefaultClientId;
    public Guid? TenantId { get; init; }
    public Guid? ActorId { get; init; }
    /// <summary>Registered loopback callback, without a port. Sign-in adds an available dynamic port.</summary>
    public Uri RedirectUri { get; init; } = new("http://localhost/corfedo/callback");
    /// <summary>Requested scopes: code and dependency read by default. <c>corfedo:repositories:security:read</c>, which reads security
    /// findings, and <c>corfedo:ai:invoke</c>, which lets the application send messages to Corfedo's agent and spend the workspace's AI
    /// budget, are accepted but not requested by default, as are <c>corfedo:tenant:contexts:read</c>, <c>corfedo:tenant:contexts:write</c> and
    /// <c>corfedo:tenant:workspace-contexts:write</c>, which read saved contexts, manage the caller's own and manage the workspace's.</summary>
    public IReadOnlyList<string> Scopes { get; init; } =
        ["corfedo:repositories:code:read", "corfedo:repositories:dependencies:read", "offline_access"];
    /// <summary>Starts the system browser for sign-in. Set it to false where no browser can open, and present
    /// <see cref="BrowserSignIn.AuthorizationUri"/> through <see cref="BrowserSignInStarted"/> instead.</summary>
    public bool OpenBrowser { get; init; } = true;
    /// <summary>Called once the authorization address is known, after the browser was started or skipped. Sign-in then waits for the
    /// callback. The handler must return promptly; it can complete sign-in later through <see cref="BrowserSignIn.CompleteAsync"/>.</summary>
    public Action<BrowserSignIn>? BrowserSignInStarted { get; init; }

    internal void Validate()
    {
        EndpointPolicy.ValidateBase(ApiBaseUri);
        if (TenantId == Guid.Empty || ActorId == Guid.Empty || string.IsNullOrWhiteSpace(ClientId) || ClientId.Any(char.IsControl)
            || !RedirectUri.IsAbsoluteUri || RedirectUri.Scheme != "http" || !RedirectUri.IsDefaultPort
            || RedirectUri.Host != "localhost"
            || RedirectUri.AbsolutePath == "/" || RedirectUri.UserInfo.Length != 0
            || RedirectUri.Query.Length != 0 || RedirectUri.Fragment.Length != 0 || RedirectUri.OriginalString.Contains('%')
            || Scopes is null || !Scopes.Contains("offline_access") || Scopes.Count < 2
            || Scopes.Any(scope => scope is not ("corfedo:repositories:code:read" or "corfedo:repositories:dependencies:read"
                or "corfedo:repositories:security:read" or "corfedo:ai:invoke" or "corfedo:tenant:contexts:read" or "corfedo:tenant:contexts:write"
                or "corfedo:tenant:workspace-contexts:write" or "offline_access")))
            throw new ArgumentException("Specify valid optional identity constraints and the registered loopback callback path.");
    }
}
