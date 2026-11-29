using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Operations;

/// <summary>Security findings in the caller's repositories and the advisories behind them. Needs
/// <c>corfedo:repositories:security:read</c>. A finding ID is unique within its repository.</summary>
public sealed partial class SecurityOperations
{
    /// <summary>The text form of <see cref="GetFindingAsync"/>: the record text the read tools return, with the repository's coverage.</summary>
    public async Task<SecurityFindingText> GetFindingTextAsync(GetSecurityFinding request, CancellationToken cancellationToken = default)
    {
        var text = await transport.PostTextAsync("api/v1/security/finding", "getSecurityFinding", request, CorfedoJson.Context.GetSecurityFinding,
            ModelValidation.Validate, cancellationToken).ConfigureAwait(false);
        return new(text.Text, CorfedoJson.ReadLabel<RepositorySecurityState>(text.Coverage, "getSecurityFinding"));
    }

    /// <summary>An advisory by ID or alias, with its affected packages and the caller's affected repositories.</summary>
    public Task<Advisory> GetAdvisoryAsync(string advisoryId, CancellationToken cancellationToken = default) =>
        transport.GetAsync(AdvisoryPath(advisoryId), "getAdvisory", CorfedoJson.Context.Advisory, ModelValidation.Validate, cancellationToken);

    /// <summary>The text form of <see cref="GetAdvisoryAsync"/>: the record text the read tools return.</summary>
    public async Task<string> GetAdvisoryTextAsync(string advisoryId, CancellationToken cancellationToken = default) =>
        (await transport.SendTextAsync(HttpMethod.Get, AdvisoryPath(advisoryId), "getAdvisory", null, cancellationToken).ConfigureAwait(false)).Text;

    private static string AdvisoryPath(string advisoryId) => !string.IsNullOrWhiteSpace(advisoryId)
        ? "api/v1/security/advisories/" + Uri.EscapeDataString(advisoryId) : throw new CorfedoClientException(CorfedoFailure.InvalidRequest, "getAdvisory");
}
