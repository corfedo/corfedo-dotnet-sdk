using Corfedo.Client.Models;
using Corfedo.Client.Serialization;

namespace Corfedo.Client.Operations;

/// <summary>
/// A repository's packages at its serving build. Needs <c>corfedo:repositories:dependencies:read</c>. A <see cref="Dependency"/> row
/// is one package version and kind of use with its uses by file, and <see cref="ListDependencies.Limit"/> counts rows. A use's
/// <see cref="DependencyUse.Contexts"/> name the lockfile target frameworks or configurations, workflow job or Dockerfile stage it is
/// limited to, and are empty when the use is in every context of its file.
/// </summary>
public sealed partial class DependenciesOperations
{
    /// <summary>The text form of <see cref="ListAsync"/>: the record text the read tools return, with the dependency coverage.</summary>
    public async Task<DependencyText> ListTextAsync(ListDependencies request, CancellationToken cancellationToken = default)
    {
        var text = await transport.PostTextAsync("api/v1/dependencies", "listDependencies", request, CorfedoJson.Context.ListDependencies,
            ModelValidation.Validate, cancellationToken).ConfigureAwait(false);
        return new(text.Text, CorfedoJson.ReadLabel<DependencyCoverageState>(text.Coverage, "listDependencies"));
    }
}
