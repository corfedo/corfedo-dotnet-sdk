using System.ComponentModel;
using Corfedo.Client;
using Corfedo.Client.Models;
using static Corfedo.Extensions.AI.ArgumentsValidation;

namespace Corfedo.Extensions.AI;

// Argument names, defaults and descriptions follow the platform MCP tools; read_chunks exists only here.
internal sealed class ReadTools(CorfedoClient client)
{
    private const string Repo = "Repository name: canonical (github.com/owner/name) or a current name (owner/name) that is unique.";
    private const string Path = "Repository-relative path with / separators.";
    private const string Next = "Continuation from the previous page.";
    private const string Repos = "Repository names or globs to restrict to.";

    internal async Task<RepositoryResult> ListRepositories(
        [Description("Repositories per page, 1–100.")] int limit = 25,
        [Description(Next)] string? next = null,
        CancellationToken ct = default) =>
        Mapping.Repositories(await client.Repositories.ListAsync(Limit(limit, 100), next, ct).ConfigureAwait(false));

    internal async Task<ScopeResult> LookupScope(
        [Description("Name prefix, case-insensitive.")] string prefix,
        [Description("Which names to return.")] ScopeNameTarget target = ScopeNameTarget.All,
        [Description("Suggestions to return, 1–50.")] int limit = 20,
        CancellationToken ct = default) =>
        Mapping.Scope(await client.Scope.LookupAsync(new() { Prefix = prefix, Target = target, Limit = Limit(limit, 50) }, ct).ConfigureAwait(false));

    internal async Task<SearchResult> SearchCode(
        [Description("Words, such as a behavior description or identifiers, are ranked by the files that contain them; \"a phrase\" in double quotes (inside quotes, \\\" is a quote) and /re/ between slashes (a regular expression, RE2 syntax) match exactly. Uppercase AND, OR and NOT combine them and parentheses group them, such as \"retry\" OR \"backoff\". -filter: negates a filter. Filters: content: (c:), file: (f:, path regex), language: (lang:, l:), sym: (declared symbol name regex), kind: (symbol kind), case:yes|no (default no), type:file|path|repo|symbol, patterntype:keyword|regexp, select:repo|symbol, repo: (r:, regex over canonical names such as github.com/owner/name), org: (exact owner), context: (saved context), depends_on:ecosystem/package with an optional @version constraint, affected_by: (advisory ID), archived:yes|no|only, fork:yes|no|only, visibility:any|public|private. Scope filters apply to the whole query; there is no revision, diff or commit search.")] string query,
        [Description("Files per page, 1–50.")] int limit = 20,
        [Description(Next)] string? next = null,
        CancellationToken ct = default) =>
        Mapping.Search(await client.Search.SearchAsync(new() { Query = Text(query, "query"), Options = new() { PageSize = Limit(limit, 50) }, Continuation = next }, ct)
            .ConfigureAwait(false));

    internal async Task<FileResult> ReadFile(
        [Description(Repo)] string repo,
        [Description(Path)] string path,
        [Description("First line to read, 1-based; default 1.")] uint? startLine = null,
        [Description("Last line to read, inclusive; default the file end. startLine - 1 reads no lines.")] uint? endLine = null,
        [Description("Maximum bytes to return, 1–262144.")] int maxBytes = 32768,
        CancellationToken ct = default)
    {
        var start = startLine ?? 1;
        Require(start >= 1 && (endLine is null || endLine + 1 >= start), "startLine must be at least 1 and endLine at least startLine - 1.");
        return Mapping.File(await client.Code.ReadFileAsync(new()
        {
            Repository = Text(repo, "repo"), Path = Text(path, "path"), Lines = new() { Start = start, End = endLine }, MaximumBytes = Limit(maxBytes, 262144)
        }, ct).ConfigureAwait(false));
    }

    internal async Task<TreeResult> ListTree(
        [Description(Repo)] string repo,
        [Description("Repository-relative directory without a trailing slash; empty for the root.")] string dir = "",
        [Description("Entries per page, 1–200.")] int limit = 100,
        [Description(Next)] string? next = null,
        CancellationToken ct = default) =>
        Mapping.Tree(await client.Code.ListTreeAsync(new()
        { Repository = Text(repo, "repo"), Directory = dir, PageSize = Limit(limit, 200), Continuation = next }, ct).ConfigureAwait(false), dir);

    internal async Task<SymbolsResult> ListFileSymbols(
        [Description(Repo)] string repo,
        [Description(Path)] string path,
        [Description("Symbols per page, 1–200.")] int limit = 100,
        [Description(Next)] string? next = null,
        CancellationToken ct = default) =>
        Mapping.Symbols(await client.Code.ListSymbolsAsync(new()
        { Repository = Text(repo, "repo"), Path = Text(path, "path"), PageSize = Limit(limit, 200), Continuation = next }, ct).ConfigureAwait(false));

    internal async Task<ChunksResult> ReadChunks(
        [Description(Repo)] string repo,
        [Description(Path)] string path,
        [Description("At most 50 half-open UTF-8 byte ranges, each [start,end].")] ulong[][]? spans = null,
        [Description("Context lines around each span, 0–20.")] int contextLines = 2,
        CancellationToken ct = default)
    {
        Require(contextLines is >= 0 and <= 20, "contextLines must be 0–20.");
        Require(spans is null || spans.Length <= 50 && spans.All(s => s is { Length: 2 } && s[1] >= s[0]), "spans must contain at most 50 [start,end] ranges.");
        return Mapping.Chunks(await client.Code.ReadChunksAsync(new()
        {
            Repository = Text(repo, "repo"), Path = Text(path, "path"), ContextLines = contextLines,
            Spans = (spans ?? []).Select(s => new CodeByteRange { Start = s[0], End = s[1] }).ToArray()
        }, ct).ConfigureAwait(false));
    }

    internal async Task<SymbolLookupResult> LookupSymbols(
        [Description("Symbol name, substring or regex, per match.")] string name,
        [Description("How name matches declared names.")] SymbolNameMatch match = SymbolNameMatch.Exact,
        [Description("Declaration kind to return.")] CodeDeclarationKind? kind = null,
        [Description("Whether name matching is case-sensitive.")] bool caseSensitive = true,
        [Description(Repos)] string[]? repos = null,
        [Description("Declarations to return, 1–50.")] int limit = 20,
        CancellationToken ct = default) =>
        Mapping.Lookup(await client.Symbols.LookupAsync(new()
        {
            Name = name, Match = match, Kind = kind, CaseSensitive = caseSensitive, Scope = Scope(repos), Options = new() { PageSize = Limit(limit, 50) }
        }, ct).ConfigureAwait(false));

    internal async Task<CompletionResult> CompleteCode(
        CodeCompletionField field,
        string prefix,
        bool caseSensitive = true,
        string[]? repos = null,
        int limit = 20,
        CancellationToken ct = default)
    {
        var result = await client.Completions.GetAsync(new()
        {
            Field = field, Prefix = prefix, CaseSensitive = caseSensitive, Scope = Scope(repos), Limit = Limit(limit, 50)
        }, ct).ConfigureAwait(false);
        return new(Mapping.Status(result.Status), Mapping.Nonempty(result.Suggestions), result.HasMore, result.ScopeReduced, result.OutputTruncated, Mapping.Reasons(result.Execution));
    }

    internal async Task<ConnectionResult> ConnectionInfo(
        CancellationToken ct = default)
    {
        var info = await client.Connection.GetAsync(ct).ConfigureAwait(false);
        return new("complete", info.TenantId, info.ActorId, info.ClientConnectionId, info.ClientId, info.Resource, info.ExpiresAt,
            new(Mapping.Nonempty(info.Permissions.Repository), Mapping.Nonempty(info.Permissions.Tenant)),
            new(Mapping.Status(info.RepositorySelection.Mode), info.RepositorySelection.Count));
    }
}
