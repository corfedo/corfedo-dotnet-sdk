using System.Text.Json.Serialization;

namespace Corfedo.Extensions.AI;

// Tool results follow the platform MCP tool results: null, false and empty values are omitted, status is always present.
internal record Result(string Status);
internal sealed record NamedRepository(string Name, string? Revision = null);
internal sealed record ScopeName(string Name);
internal sealed record RepositoryResult(NamedRepository[]? Repos, string? Next);
internal sealed record OwnerName(string Name, int RepositoryCount);
internal sealed record ScopeResult(ScopeName[]? Repos, ScopeName[]? Contexts, OwnerName[]? Owners);
internal sealed record Incomplete(string Repo, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string State, string? Failure, string[]? Reasons);
internal sealed record Ignored([property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Kind, string Value, bool Excluded);
internal sealed record Exclusion(string Qualifier, string Value, bool Negated, string Reason, int Repos);
// Parent is a file-local symbol id, as listed by list_file_symbols at the same revision.
internal sealed record LookupSymbol(string Name, string Kind, uint[] Lines, uint? Parent, string? Snippet);
// One-based inclusive lines of each match; symbols are the declarations of type:symbol results.
internal sealed record SearchFile(string Path, uint[][]? Lines, string? Snippet, LookupSymbol[]? Symbols);
// Results grouped by repository revision in rank order; repository results have no revision or files.
internal sealed record SearchRepository(string Repo, string? Revision, SearchFile[]? Files);
internal sealed record SearchResult(string Status, SearchRepository[]? Repos,
    Incomplete[]? Incomplete, string[]? Reasons, Ignored[]? Ignored,
    Exclusion[]? Exclusions, bool ScopeReduced, bool Truncated, string[]? NotSearched, string? Next) : Result(Status);
internal sealed record SymbolFile(string Path, LookupSymbol[]? Symbols);
internal sealed record SymbolRepository(string Repo, string Revision, SymbolFile[]? Files);
internal sealed record SymbolLookupResult(string Status, SymbolRepository[]? Repos, Incomplete[]? Incomplete,
    string[]? Reasons, Ignored[]? Ignored, bool ScopeReduced, bool Truncated, bool More) : Result(Status);
internal sealed record FileResult(string Status, string Repo, string Path, string? Revision = null, string? CurrentRevision = null,
    string? Language = null, uint[]? Lines = null, uint? LineCount = null, string? Encoding = null, string? Text = null,
    bool Truncated = false, bool LastLinePartial = false, uint? NextLine = null) : Result(Status);
internal sealed record TreeFile(string Name, [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] ulong Size);
internal sealed record TreeResult(string Status, string? Revision, string? CurrentRevision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string Dir, string[]? Dirs, TreeFile[]? Files, string[]? Reasons, string? Next) : Result(Status);
internal sealed record FileSymbol([property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] uint Id, string Name, string Kind, uint[] Lines, uint? Parent);
internal sealed record SymbolsResult(string Status, string? Revision, string? CurrentRevision, FileSymbol[]? Symbols, string[]? Reasons, string? Next) : Result(Status);
internal sealed record Chunk(uint[] Lines, ulong[] Bytes, string Text);
internal sealed record ChunksResult(string Status, string? Revision, string? CurrentRevision, Chunk[]? Chunks, bool Truncated, string[]? Reasons) : Result(Status);
internal sealed record CompletionResult(string Status, string[]? Suggestions, bool More, bool ScopeReduced, bool Truncated, string[]? Reasons) : Result(Status);
internal sealed record Permissions(string[]? Repository, string[]? Tenant);
internal sealed record Selection(string Mode, int Count);
internal sealed record ConnectionResult(string Status, Guid Tenant, Guid Actor, Guid Connection, string Client,
    string Resource, DateTimeOffset Expires, Permissions Permissions, Selection Repos) : Result(Status);
