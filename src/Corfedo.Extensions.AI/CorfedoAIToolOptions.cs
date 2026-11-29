namespace Corfedo.Extensions.AI;

[Flags]
public enum CorfedoAIToolGroups
{
    None = 0,
    Search = 1,
    Code = 2,
    Catalog = 4,
    Diagnostics = 8,
    Default = Search | Code | Catalog
}

public sealed class CorfedoAIToolOptions
{
    public CorfedoAIToolGroups Groups { get; init; } = CorfedoAIToolGroups.Default;
    /// <summary>Additional exact tool names, unioned with Groups. Set Groups to None for individual selection.</summary>
    public IReadOnlyList<string> Tools { get; init; } = [];
    /// <summary>Maximum UTF-8 JSON result size. Oversize results fail without dropping entries or returning a skipping cursor.</summary>
    public int MaximumResultBytes { get; init; } = 512 * 1024;
}
