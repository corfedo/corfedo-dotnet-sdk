using System.Text.Json;
using Corfedo.Client.Models;

namespace Corfedo.Client.Serialization;

// These checks concern code-search semantics; STJ owns JSON structure and types.
internal static class ModelValidation
{
    private static void Require(bool condition)
    {
        if (!condition) throw new JsonException("The model violates a public API invariant.");
    }

    private static void Bounds(int? value, int minimum, int maximum) => Require(value is null || value >= minimum && value <= maximum);
    // A repository name, an optional full or prefix commit SHA (7–64 hexadecimal characters) and, for files, a non-empty path.
    private static void Address(string repository, string? revision, string? path = "")
    {
        Require(!string.IsNullOrWhiteSpace(repository) && path is not null);
        Require(revision is null || revision.Length is >= 7 and <= 64 && revision.All(char.IsAsciiHexDigit));
    }
    private static void Validate(CodeByteRange range) => Require(range is not null && range.End >= range.Start);
    // One-based inclusive; an empty range ends one line before it starts.
    private static void Validate(CodeLineRange range) => Require(range is not null && range.Start >= 1 && range.End + 1 >= range.Start);
    private static void Revision(string revision) => Require(!string.IsNullOrEmpty(revision));
    private static void Validate(CodeSearchOptions options)
    {
        Require(options is not null);
        Bounds(options!.PageSize, 1, 1000);
        Bounds(options.MaxRangesPerHit, 1, 256);
        Bounds(options.SnippetBytes, 0, 16384);
        Bounds(options.MaximumFileBytes, 1, 32 * 1024 * 1024);
        Bounds(options.DeadlineMilliseconds, 1, int.MaxValue);
    }

    private static void Validate(SearchCodeOptions options)
    {
        Require(options is not null);
        Bounds(options!.PageSize, 1, 1000);
        Bounds(options.MaxRangesPerHit, 1, 256);
        Bounds(options.SnippetBytes, 0, 16384);
        Bounds(options.MaximumFileBytes, 1, 32 * 1024 * 1024);
        Bounds(options.DeadlineMilliseconds, 1, int.MaxValue);
    }

    private static void Validate(SearchScope? scope)
    {
        if (scope is null) return;
        Require(scope.ExcludedRepositories is not null);
        foreach (var selector in (scope.Repositories ?? []).Concat(scope.ExcludedRepositories!))
        {
            // Regex selectors only report ignored repo: filters in responses.
            Require(selector is not null and not RepositoryRegexSelector and not UnknownRepositorySelector);
            if (selector is RepositoryIdSelector id) Require(id.RepositoryId > 0);
        }
        if (scope.Directory is { } directory) Require(directory.RepositoryId > 0);
    }

    internal static void Validate(SearchCode request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(!string.IsNullOrWhiteSpace(request.Query));
        Validate(request.Options); Validate(request.Scope);
    }
    internal static void Validate(LookupScopeNames request) { ArgumentNullException.ThrowIfNull(request); Bounds(request.Limit, 1, 50); }
    internal static void Validate(ReadCodeFile request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Address(request.Repository, request.Revision, request.Path); Require(request.Path.Length > 0);
        Require(request.Lines is null || request.Bytes is null);
        if (request.Lines is { } lines) Require(lines.Start >= 1 && (lines.End is null || lines.End + 1 >= lines.Start));
        if (request.Bytes is { } bytes) Validate(bytes);
        Bounds(request.MaximumBytes, 1, 1024 * 1024);
        Bounds(request.DeadlineMilliseconds, 1, int.MaxValue);
    }
    internal static void Validate(ListCodeTree request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Address(request.Repository, request.Revision, request.Directory); Require(!request.Directory.EndsWith('/'));
        Bounds(request.PageSize, 1, 1000);
        Bounds(request.DeadlineMilliseconds, 1, int.MaxValue);
    }
    internal static void Validate(ListCodeSymbols request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Address(request.Repository, request.Revision, request.Path); Require(request.Path.Length > 0);
        Bounds(request.PageSize, 1, 1000);
        Bounds(request.DeadlineMilliseconds, 1, int.MaxValue);
    }
    internal static void Validate(ReadCodeChunks request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Address(request.Repository, request.Revision, request.Path); Require(request.Path.Length > 0);
        Require(request.Spans is not null && request.Spans.Count <= 1000);
        foreach (var span in request.Spans!) Validate(span);
        Bounds(request.ContextLines, 0, 1000);
        Bounds(request.MaximumChunks, 1, 100);
        Bounds(request.MaximumBytes, 1, 1024 * 1024);
        Bounds(request.DeadlineMilliseconds, 1, int.MaxValue);
    }
    internal static void Validate(LookupCodeSymbols request) { ArgumentNullException.ThrowIfNull(request); Require(!string.IsNullOrEmpty(request.Name)); Validate(request.Options); Validate(request.Scope); }
    internal static void Validate(CompleteCode request) { ArgumentNullException.ThrowIfNull(request); Validate(request.Scope); Bounds(request.Limit, 1, 1000); Bounds(request.DeadlineMilliseconds, 1, int.MaxValue); }

    internal static void Validate(ConnectionInfo info)
    {
        Require(info.ActorId != Guid.Empty && info.TenantId != Guid.Empty
        && info.ClientConnectionId != Guid.Empty && info.ClientId.Length > 0 && info.Resource.Length > 0
        && info.Kind is "interactive" or "apiKey" && info.ActorKind is "user" or "serviceAccount"
        && (info.Kind != "apiKey" || info.DpopBound) && info.ExpiresAt.Offset == TimeSpan.Zero && info.RepositorySelection.Count >= 0);
        foreach (var permission in info.Permissions.Repository.Concat(info.Permissions.Tenant))
            Require(permission is not null);
    }
    internal static void Validate(RepositoryPage page)
    {
        Require(page.NextCursor is null or { Length: > 0 });
        foreach (var repository in page.Repositories) Require(repository is not null && repository.RepositoryId > 0 && repository.Name.Length > 0);
    }
    internal static void Validate(ScopeNameSuggestions result)
    {
        foreach (var suggestion in result.Matches)
        {
            Require(suggestion is not null);
            if (suggestion is RepositoryNameSuggestion repository) Require(repository.RepositoryId > 0);
        }
    }
    // A result type this version does not know names no rule for its results; a result of an unknown kind is kept as received.
    internal static void Validate(CodeSearchPage page)
    {
        var type = page.ResultType.Known;
        foreach (var result in page.Results)
        {
            switch (result)
            {
                case CodeFileSearchResult file:
                    Require(type is null or CodeResultType.File or CodeResultType.Path);
                    Require(file.RepositoryId > 0 && file.Repository.Length > 0 && !string.IsNullOrEmpty(file.Path)); Revision(file.Revision);
                    if (type == CodeResultType.Path) Require(file.ContentMatch is null);
                    if (file.ContentMatch is { } match)
                    {
                        Require(match.Ranges.Count <= 256);
                        ulong end = 0;
                        foreach (var range in match.Ranges)
                        { Validate(range); Require(range.End > range.Start && range.Start >= end); end = range.End; }
                        foreach (var chunk in match.Chunks)
                        {
                            Validate(chunk.Bytes); Validate(chunk.Lines);
                            var bytes = System.Text.Encoding.UTF8.GetByteCount(chunk.Content);
                            Require(chunk.Bytes.End - chunk.Bytes.Start == (ulong)bytes);
                            foreach (var range in chunk.Highlights) { Validate(range); Require(range.End <= (ulong)bytes); }
                        }
                    }
                    break;
                case CodeRepositorySearchResult repo:
                    Require(type is null or CodeResultType.Repository && repo.RepositoryId > 0 && !string.IsNullOrEmpty(repo.Repository));
                    break;
                case CodeSymbolSearchResult symbol:
                    Require(type is null or CodeResultType.Symbol);
                    Require(symbol.RepositoryId > 0 && symbol.Repository.Length > 0); Revision(symbol.Revision);
                    if (symbol.Symbol is { } declaration) Validate(declaration);
                    break;
                case UnknownCodeSearchResult: break;
                default: throw new JsonException("A search result cannot be null.");
            }
        }
        foreach (var coverage in page.Repositories) Require(coverage is not null && coverage.RepositoryId > 0 && coverage.Repository.Length > 0);
        foreach (var text in page.UnsearchedTexts) Require(text is not null);
        if (page.DeclarationTotals is { } totals)
        {
            foreach (var repository in totals.Repositories) Require(repository is not null && repository.RepositoryId > 0 && repository.Repository.Length > 0);
            foreach (var language in totals.Languages) Require(language is not null);
        }
        Validate(page.Scope);
        Require(page.Coverage.Total >= 0 && page.Coverage.Complete >= 0 && page.Coverage.Partial >= 0 && page.Coverage.Unavailable >= 0);
    }
    internal static void Validate(CodeFileResult result)
    {
        Require(result.Repository.Length > 0 && result.Path.Length > 0);
        if (result.Bytes is { } range)
        {
            Validate(range);
            Require(range.End <= result.FileSizeBytes && range.End - range.Start == (ulong)result.Content.Length);
        }
        if (result.Lines is { } lines) Validate(lines);
    }
    internal static void Validate(CodeTreePage page) { Require(page.Repository.Length > 0); foreach (var entry in page.Entries) Require(entry is not null && entry.Path.Length > 0); }
    private static void Validate(CodeSymbol symbol)
    {
        if (symbol is null) throw new JsonException("A symbol entry cannot be null.");
        Validate(symbol.Bytes);
        Validate(symbol.Lines);
    }
    internal static void Validate(CodeSymbolPage page) { Require(page.Repository.Length > 0 && page.Path.Length > 0); foreach (var symbol in page.Symbols) Validate(symbol); }
    internal static void Validate(CodeChunkResult result)
    {
        Require(result.Repository.Length > 0 && result.Path.Length > 0);
        foreach (var chunk in result.Chunks)
        {
            Require(chunk is not null);
            Validate(chunk!.Bytes);
            Validate(chunk.Lines);
            foreach (var highlight in chunk.Highlights) Validate(highlight);
        }
    }
    internal static void Validate(CodeSymbolLookupPage page)
    {
        Validate(page.Scope);
        foreach (var coverage in page.Repositories) Require(coverage is not null && coverage.RepositoryId > 0 && coverage.Repository.Length > 0);
        foreach (var match in page.Matches) { Require(match is not null && match.RepositoryId > 0); Revision(match!.Revision); if (match.Symbol is { } symbol) Validate(symbol); }
    }
    internal static void Validate(CodeCompletions result) { foreach (var suggestion in result.Suggestions) Require(suggestion is not null); }
    private static void Validate(ResolvedSearchScope? scope)
    {
        if (scope is null) return;
        Require(scope.IncludedCount >= 0 && scope.ExcludedCount >= 0);
        foreach (var ignored in scope.Ignored) Require(ignored is not null);
        foreach (var exclusion in scope.Exclusions) Require(exclusion is not null && exclusion.Repositories >= 0);
        foreach (var context in scope.Contexts) Require(context is not null && context.ContextId != Guid.Empty && context.Name.Length > 0);
    }
    internal static void Validate(CreateSavedContext request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(!string.IsNullOrWhiteSpace(request.Name) && System.Enum.IsDefined(request.Owner));
        Validate(request.Repositories);
    }
    internal static void Validate(ChangeSavedContext request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(request.Revision > 0 && (request.Name is null || !string.IsNullOrWhiteSpace(request.Name)));
        Validate(request.Add);
        Validate(request.Remove);
    }
    // Context membership is a static list, so repositories are selected by ID or exact name only.
    private static void Validate(IReadOnlyList<RepositorySelector>? selectors)
    {
        foreach (var selector in selectors ?? [])
            Require(selector is RepositoryIdSelector { RepositoryId: > 0 } or RepositoryNameSelector { Name.Length: > 0 });
    }
    internal static void Validate(SavedContextList list) { foreach (var context in list.Contexts) Validate(context); }
    internal static void Validate(SavedContextDetail detail)
    {
        Validate(detail.Context);
        foreach (var repository in detail.Repositories)
            Require(repository is not null && repository.RepositoryId > 0 && repository.Name.Length > 0);
    }
    internal static void Validate(SavedContext context) =>
        Require(context is not null && context.ContextId != Guid.Empty && context.Name.Length > 0
            && context.Revision > 0 && context.RepositoryCount >= 0 && context.InaccessibleCount is null or >= 0);
    internal static void Validate(ApiFailure error) { Require(error.RetryAfterSeconds is null or >= 0); }

    // Dependency and security reads: the server's page limits, and a cursor only as a previous page returned it.
    private static void Cursor(string? cursor) => Require(cursor is not { Length: 0 });
    private static void Package(string name) => Require(!string.IsNullOrEmpty(name));
    internal static void Validate(ListDependencies request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(!string.IsNullOrWhiteSpace(request.Repository));
        Bounds(request.Limit, 1, 100); Cursor(request.Cursor);
    }
    internal static void Validate(CompletePackages request) { ArgumentNullException.ThrowIfNull(request); Bounds(request.Limit, 1, 20); }
    internal static void Validate(GetPackageUsage request) { ArgumentNullException.ThrowIfNull(request); Package(request.Name); }
    // One version is an origin and its version text together.
    internal static void Validate(ListPackageUses request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Package(request.Name); Require(request.Origin is null == request.Version is null);
        Bounds(request.Limit, 1, 100); Cursor(request.Cursor); Require(request.Revision is not { Length: 0 });
    }
    internal static void Validate(ListSecurityFindings request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(request.States is not null && request.Severities is not null && request.Classifications is not null);
        Bounds(request.Limit, 1, 100); Cursor(request.Cursor);
    }
    // Finding IDs are positive decimal numbers, unique within their repository.
    internal static void Validate(GetSecurityFinding request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(!string.IsNullOrWhiteSpace(request.Repository) && long.TryParse(request.FindingId, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var finding) && finding > 0);
    }
    internal static void Validate(ListPackageFindings request) { ArgumentNullException.ThrowIfNull(request); Package(request.Name); }
    internal static void Validate(ListAdvisories request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(request.Severities is not null);
        Bounds(request.Limit, 1, 100); Cursor(request.Cursor);
    }
    internal static void Validate(DependencyPage page) => Require(page.Repository.Length > 0 && page.Gaps.All(x => x is not null)
        && page.Dependencies.All(x => x is not null && x.Files.All(f => f is not null && f.Uses.All(u => u is not null && u.Contexts.All(c => c is not null)))));
    internal static void Validate(PackageCompletions result) => Require(result.Packages.All(x => x is not null) && Valid(result.Coverage));
    internal static void Validate(PackageUsage result) => Require(result.Versions.All(x => x is not null) && Valid(result.Coverage));
    private static bool Valid(DependencyCoverage coverage) => coverage is not null && coverage.NotAnalysed.All(x => x is not null)
        && coverage.Gaps.All(x => x is not null);
    internal static void Validate(PackageUsePage page) => Require(page.Revision.Length > 0 && page.Uses.All(x => x is not null
        && x.Files.All(f => f is not null && f.Findings.All(n => n is not null) && f.Uses.All(u => u is not null && u.Contexts.All(c => c is not null)))));
    internal static void Validate(SecurityFindingPage page) => Require(page.Findings.All(x => x is not null));
    internal static void Validate(SecurityFindingDetail detail) =>
        Require(detail.Finding is not null && detail.Matches.All(x => x is not null) && detail.Instances.All(x => x is not null)
            && detail.Declarations.All(x => x is not null) && detail.RelatedFindings.All(x => x is not null));
    internal static void Validate(PackageFindings result) => Require(result.Versions.All(x => x is not null));
    internal static void Validate(AdvisoryPage page) => Require(page.Advisories.All(x => x is not null));
    internal static void Validate(Advisory advisory) =>
        Require(advisory.Heading is not null && advisory.Records.All(x => x is not null) && advisory.AffectedPackages.All(x => x is not null)
            && advisory.AffectedInWorkspace.All(x => x is not null));

    // The server's bounds of a message: 1–100,000 characters of text, at most 32 references and 16 client tools with distinct names.
    internal static void Validate(SendAiMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Require(message.ClientMessageId is { } id && id != Guid.Empty && message.ConversationId != Guid.Empty);
        Require(!string.IsNullOrWhiteSpace(message.Text) && message.Text.Length <= 100_000);
        Require(message.References is null || message.References.Count <= 32 && message.References.All(x => x is not null));
        Require(message.ClientTools is null || message.ClientTools.Count <= 16 && message.ClientTools.All(x => x is not null && x.Name.Length > 0)
            && message.ClientTools.Select(x => x.Name).Distinct(StringComparer.Ordinal).Count() == message.ClientTools.Count);
        Require(message.Tools is null || message.Tools.All(x => !string.IsNullOrEmpty(x)));
        // Requests are closed: a selector this version does not know is not sent.
        Require(message.Sources?.Repositories is not { } selectors || selectors.All(x => x is not null and not UnknownRepositorySelector));
    }

    // 1–64 results for distinct calls, each exactly one of output and error of at most 64 KiB of JSON.
    internal static void Validate(SubmitAiToolResults request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Require(request.Results is { Count: >= 1 and <= 64 } && request.Results.All(x => x is not null && x.CallId != Guid.Empty)
            && request.Results.Select(x => x.CallId).Distinct().Count() == request.Results.Count);
        foreach (var result in request.Results)
        {
            Require(result.Output is null != result.Error is null);
            var value = (result.Output ?? result.Error)!.Value;
            Require(value.ValueKind != JsonValueKind.Undefined && System.Text.Encoding.UTF8.GetByteCount(value.GetRawText()) <= 64 * 1024);
        }
    }

    internal static void Validate(AiRunResult result) =>
        Require(result.RequiredCalls.All(x => x is not null) && (result.Status != AiRunStatus.Ended || result.Outcome is not null));
    internal static void Validate(AiRunSnapshotEvent snapshot) =>
        Require(snapshot.Steps.All(x => x is not null) && snapshot.PendingCalls.All(x => x is not null)
            && (snapshot.Status != AiRunStatus.Ended || snapshot.Outcome is not null));
    internal static void Validate(AiRunCancellation result) { }
    internal static void Validate(AiProfileList list) => Require(list.Profiles.All(x => x is not null));
    internal static void Validate(AiConversationPage page) => Require(page.Conversations.All(x => x is not null));
    internal static void Validate(AiConversation conversation) => Require(conversation.Messages.All(x => x is not null && x.Runs.All(y => y is not null)));
}
