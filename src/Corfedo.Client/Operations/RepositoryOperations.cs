using System.Globalization;
using Corfedo.Client.Http;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Operations;

public sealed class RepositoryOperations
{
    private readonly ApiTransport transport;
    internal RepositoryOperations(ApiTransport transport) => this.transport = transport;

    /// <summary>One page of the repositories this connection can read; <paramref name="cursor"/> is the previous page's <c>NextCursor</c>.</summary>
    public Task<RepositoryPage> ListAsync(int limit = 25, string? cursor = null, CancellationToken cancellationToken = default)
    {
        if (limit is < 1 or > 100 || cursor is { Length: 0 })
            throw new CorfedoClientException(CorfedoFailure.InvalidRequest, "listRepositories");
        var path = "api/v1/repositories?limit=" + limit.ToString(CultureInfo.InvariantCulture);
        if (cursor is not null) path += "&cursor=" + Uri.EscapeDataString(cursor);
        return transport.GetAsync(path, "listRepositories", CorfedoJson.Context.RepositoryPage,
            ModelValidation.Validate, cancellationToken);
    }
}
