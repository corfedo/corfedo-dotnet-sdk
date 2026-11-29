using Corfedo.Client.Models;

namespace Corfedo.Extensions.AI;

internal static class ArgumentsValidation
{
    internal static void Require(bool condition, string guidance)
    { if (!condition) throw new CorfedoAIToolException("InvalidArguments", guidance); }
    internal static int Limit(int limit, int maximum)
    { Require(limit >= 1 && limit <= maximum, $"limit must be between 1 and {maximum}."); return limit; }
    internal static string Text(string? value, string name)
    { Require(!string.IsNullOrWhiteSpace(value), $"{name} must be nonempty text."); return value!; }
    internal static SearchScope? Scope(string[]? repos)
    {
        if (repos is null) return null;
        Require(repos.All(r => !string.IsNullOrWhiteSpace(r)), "repos must contain nonempty names or globs.");
        return new() { Repositories = repos.Select<string, RepositorySelector>(r => r.IndexOfAny(['*', '?']) >= 0
            ? new RepositoryGlobSelector { Pattern = r } : new RepositoryNameSelector { Name = r }).ToArray() };
    }
}
