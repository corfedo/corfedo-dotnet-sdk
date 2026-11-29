using System.Globalization;
using System.Net;
using Corfedo.Client.Http;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Operations;

/// <summary>Saved contexts: named repository lists of the caller or of the workspace. A member's personal context wins over a
/// workspace context of the same name. Changes and deletes name the revision they were based on; a stale revision or a duplicate
/// name fails with the server code <c>conflict</c>.</summary>
public sealed class ContextOperations
{
    private readonly ApiTransport transport;
    internal ContextOperations(ApiTransport transport) => this.transport = transport;

    /// <summary>The caller's personal contexts, then the workspace contexts, each ordered by name.</summary>
    public Task<SavedContextList> ListAsync(CancellationToken cancellationToken = default) =>
        transport.GetAsync("api/v1/contexts", "listContexts", CorfedoJson.Context.SavedContextList, ModelValidation.Validate, cancellationToken);

    /// <summary>A context with the repositories the caller can read.</summary>
    public Task<SavedContextDetail> GetAsync(Guid contextId, CancellationToken cancellationToken = default) =>
        transport.GetAsync(Path(contextId, "getContext"), "getContext", CorfedoJson.Context.SavedContextDetail, ModelValidation.Validate,
            cancellationToken);

    /// <summary>Creates a context. Repositories are selected by ID or by exact name.</summary>
    public Task<SavedContext> CreateAsync(CreateSavedContext request, CancellationToken cancellationToken = default) =>
        transport.SendAsync(HttpMethod.Post, "api/v1/contexts", "createContext", request, CorfedoJson.Context.CreateSavedContext,
            ModelValidation.Validate, CorfedoJson.Context.SavedContext, ModelValidation.Validate, HttpStatusCode.Created, cancellationToken);

    /// <summary>Renames, describes, adds or removes repositories at <see cref="ChangeSavedContext.Revision"/>. An empty description
    /// removes it.</summary>
    public Task<SavedContext> ChangeAsync(Guid contextId, ChangeSavedContext request, CancellationToken cancellationToken = default) =>
        transport.SendAsync(HttpMethod.Patch, Path(contextId, "changeContext"), "changeContext", request, CorfedoJson.Context.ChangeSavedContext,
            ModelValidation.Validate, CorfedoJson.Context.SavedContext, ModelValidation.Validate, HttpStatusCode.OK, cancellationToken);

    /// <summary>Deletes a context at <paramref name="revision"/>.</summary>
    public Task DeleteAsync(Guid contextId, ulong revision, CancellationToken cancellationToken = default)
    {
        if (revision == 0) throw new CorfedoClientException(CorfedoFailure.InvalidRequest, "deleteContext");
        return transport.DeleteAsync(Path(contextId, "deleteContext") + "?revision=" + revision.ToString(CultureInfo.InvariantCulture),
            "deleteContext", cancellationToken);
    }

    private static string Path(Guid contextId, string operation) => contextId != Guid.Empty
        ? $"api/v1/contexts/{contextId:D}" : throw new CorfedoClientException(CorfedoFailure.InvalidRequest, operation);
}
