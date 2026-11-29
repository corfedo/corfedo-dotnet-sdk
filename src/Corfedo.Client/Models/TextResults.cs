namespace Corfedo.Client.Models;

/// <summary>The text form of a repository's dependency list and its dependency coverage, <see cref="DependencyPage.State"/>.</summary>
public sealed record DependencyText(string Text, Open<DependencyCoverageState> State);

/// <summary>The text form of a security finding and its repository's coverage, <see cref="SecurityFindingDetail.CoverageState"/>.</summary>
public sealed record SecurityFindingText(string Text, Open<RepositorySecurityState> CoverageState);
