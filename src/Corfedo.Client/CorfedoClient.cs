using Corfedo.Client.Ai;
using Corfedo.Client.Authentication;
using Corfedo.Client.Http;
using Corfedo.Client.Operations;
using Corfedo.Client.Pagination;

namespace Corfedo.Client;

public sealed class CorfedoClient : IDisposable
{
    private readonly ApiTransport transport;
    private IDisposable? ownedCredential;
    public ConnectionOperations Connection { get; }
    public RepositoryOperations Repositories { get; }
    public ScopeOperations Scope { get; }
    public ContextOperations Contexts { get; }
    public SearchOperations Search { get; }
    public CodeOperations Code { get; }
    public SymbolsOperations Symbols { get; }
    public CompletionsOperations Completions { get; }
    public DependenciesOperations Dependencies { get; }
    public PackagesOperations Packages { get; }
    public SecurityOperations Security { get; }
    public CorfedoPages Pages { get; }
    public AiOperations Ai { get; }

    /// <summary>Creates an API-key client without connecting. The first operation discovers and verifies its connection.</summary>
    public CorfedoClient(Uri apiBaseUri, CorfedoApiKey apiKey, CorfedoClientOptions? options = null)
        : this(apiBaseUri, new ApiKeyCredential(apiBaseUri, apiKey, options ?? new()), options ?? new(), null) { }

    public static async Task<CorfedoClient> FromApiKeyFileAsync(string path, CorfedoClientOptions? options = null, CancellationToken cancellationToken = default)
    {
        var key = await CorfedoApiKey.FromFileAsync(path, cancellationToken).ConfigureAwait(false);
        return new(key.ApiBaseUri, key, options);
    }

    /// <summary>Creates a client for a complete human session, verified lazily on the first operation. Calls fail with
    /// <see cref="CorfedoFailure.AuthenticationRequired"/> once its access token expires.</summary>
    public CorfedoClient(CorfedoCredentials session, CorfedoClientOptions? options = null)
        : this(session?.Binding?.ApiBaseUri ?? throw new ArgumentException("A complete session is required."),
            new SessionCredential(session, options ?? new()), options ?? new(), null) { }

    /// <summary>Creates a client for a complete human session whose credentials <paramref name="renew"/> replaces shortly before the
    /// access token expires, so long calls such as AI run streams continue.</summary>
    public CorfedoClient(CorfedoCredentials session, CorfedoSessionRenewal renew, CorfedoClientOptions? options = null)
        : this(session?.Binding?.ApiBaseUri ?? throw new ArgumentException("A complete session is required."),
            new SessionCredential(session, options ?? new(), renew ?? throw new ArgumentNullException(nameof(renew))), options ?? new(), null) { }

    internal CorfedoClient(Uri apiBaseUri, ICorfedoCredential credential, CorfedoClientOptions options, HttpMessageHandler? handler)
    {
        try { transport = new ApiTransport(apiBaseUri, credential, options, handler); }
        catch { (credential as IDisposable)?.Dispose(); throw; }
        ownedCredential = credential as IDisposable;
        Connection = new(transport);
        Repositories = new(transport);
        Scope = new(transport);
        Contexts = new(transport);
        Search = new(transport);
        Code = new(transport);
        Symbols = new(transport);
        Completions = new(transport);
        Dependencies = new(transport);
        Packages = new(transport);
        Security = new(transport);
        Pages = new(this);
        Ai = new(transport, options);
    }

    public void Dispose()
    {
        transport.Dispose();
        ownedCredential?.Dispose();
    }
}
