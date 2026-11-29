using System.Buffers;
using System.Globalization;
using System.Text;
using Corfedo.Client.Models;

namespace Corfedo.Extensions.AI;

// Maps API results to the platform MCP tool result shapes.
internal static class Mapping
{
    internal static string Id(long value) => value.ToString(CultureInfo.InvariantCulture);
    internal static string Status<T>(T value) where T : struct, Enum => System.Text.Json.JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
    // A response label as received, also one this version does not know.
    internal static string Status<T>(Open<T> value) where T : struct, Enum => value.Label;
    internal static T[]? Nonempty<T>(IEnumerable<T> values) { var array = values.ToArray(); return array.Length == 0 ? null : array; }
    internal static string[]? Reasons(CodeSearchExecution? execution, IReadOnlyList<CodeSearchCoverage>? coverage = null) =>
        Nonempty((execution?.PartialReasons ?? []).Concat((coverage ?? []).SelectMany(c => c.PartialReasons)).Distinct().Select(x => Status(x)));
    private static Incomplete[]? Coverage(IReadOnlyList<CodeSearchCoverage> coverage) => Nonempty(coverage
        // A state this version does not know is reported with its label.
        .Where(c => c.State.Known is not (SearchCoverageState.Complete or SearchCoverageState.Continuable))
        .Select(c => new Incomplete(c.Repository,
            Status(c.State), c.Failure == SearchCoverageFailure.None ? null : Status(c.Failure), Nonempty(c.PartialReasons.Distinct().Select(x => Status(x))))));
    private static Ignored[]? Ignored(ResolvedSearchScope? scope) => Nonempty((scope?.Ignored ?? []).Select(entry => entry switch
    {
        IgnoredContextSelection context => new Ignored("context", context.Name ?? context.ContextId?.ToString("D") ?? "", false),
        IgnoredOrganizationSelection organization => new Ignored("org", organization.Namespace, organization.Excluded),
        IgnoredRepositorySelection repository => new Ignored("repo", repository.Selector switch
        {
            RepositoryNameSelector name => name.Name,
            RepositoryGlobSelector glob => glob.Pattern,
            RepositoryRegexSelector regex => regex.Pattern,
            RepositoryIdSelector id => Id(id.RepositoryId),
            UnknownRepositorySelector unknown => unknown.Json.GetRawText(),
            _ => throw new InvalidOperationException("A repository selector cannot be null.")
        }, repository.Excluded),
        // An entry of a kind this version does not know keeps its kind, with its JSON as the value.
        UnknownIgnoredScopeEntry unknown => new Ignored(unknown.Kind, unknown.Json.GetRawText(),
            unknown.Json.TryGetProperty("excluded", out var excluded) && excluded.ValueKind == System.Text.Json.JsonValueKind.True),
        _ => throw new InvalidOperationException("An ignored scope entry cannot be null.")
    }));

    internal static RepositoryResult Repositories(RepositoryPage page) =>
        new(Nonempty(page.Repositories.Select(r => new NamedRepository(r.Name, r.Revision))), page.NextCursor);
    internal static ScopeResult Scope(ScopeNameSuggestions result) =>
        new(Nonempty(result.Matches.OfType<RepositoryNameSuggestion>().Select(r => new ScopeName(r.Name))),
            Nonempty(result.Matches.OfType<ContextNameSuggestion>().Select(c => new ScopeName(c.Name))),
            Nonempty(result.Matches.OfType<OwnerNameSuggestion>().Select(o => new OwnerName(o.Name, o.RepositoryCount))));

    internal static SearchResult Search(CodeSearchPage page) => new(Status(page.Status), Group(page.Results),
        Coverage(page.Repositories), Reasons(page.Execution, page.Repositories), Ignored(page.Scope),
        Nonempty((page.Scope?.Exclusions ?? []).Select(x => new Exclusion(x.Qualifier, x.Value, x.Negated, Status(x.Reason), x.Repositories))), page.ScopeReduced, page.OutputTruncated,
        Nonempty(page.UnsearchedTexts), page.Continuation);
    // Repository revisions and their files keep the order of their first result; results within a file keep theirs. Symbols
    // whose declaration could not be read are left out; their repository is reported in incomplete.
    private static SearchRepository[]? Group(IReadOnlyList<CodeSearchResult> results)
    {
        var repositories = new List<(string Repo, string? Revision, List<(string Path, List<CodeSearchResult> Items)> Files)>();
        foreach (var result in results)
        {
            // Results of a kind this version does not know have no repository and path to group by, so the tool leaves them out.
            if (result is CodeSymbolSearchResult { Status.Known: not CodeReadStatus.Found } or UnknownCodeSearchResult) continue;
            var (repo, revision, path) = result switch
            {
                CodeFileSearchResult file => (file.Repository, file.Revision, file.Path),
                CodeSymbolSearchResult symbol => (symbol.Repository, (string?)symbol.Revision, symbol.Path!),
                CodeRepositorySearchResult repository => (repository.Repository, null, ""),
                _ => throw new CorfedoAIToolException("ProtocolIncompatible", "Unsupported search result.")
            };
            var index = repositories.FindIndex(x => x.Repo == repo && x.Revision == revision);
            if (index < 0) { repositories.Add((repo, revision, [])); index = repositories.Count - 1; }
            if (result is CodeRepositorySearchResult) continue;
            var files = repositories[index].Files;
            var position = files.FindIndex(x => x.Path == path);
            if (position < 0) { files.Add((path, [])); position = files.Count - 1; }
            files[position].Items.Add(result);
        }
        return Nonempty(repositories.Select(repository => new SearchRepository(repository.Repo, repository.Revision,
            Nonempty(repository.Files.Select(file => File(file.Path, file.Items))))));
    }
    private static SearchFile File(string path, List<CodeSearchResult> items)
    {
        var matches = items.OfType<CodeFileSearchResult>().ToArray();
        var chunks = matches.SelectMany(match => match.ContentMatch?.Chunks ?? []).ToArray();
        return new(path, Nonempty(chunks.SelectMany(MatchLines).Distinct(LineComparer)), chunks.FirstOrDefault()?.Content,
            Nonempty(items.OfType<CodeSymbolSearchResult>().Select(symbol => Symbol(symbol.Symbol!, symbol.Snippet))));
    }
    // A highlight's lines are the chunk's first line plus the line breaks in the chunk before the highlight's first and last byte.
    private static IEnumerable<uint[]> MatchLines(CodeSourceChunk chunk)
    {
        var content = Encoding.UTF8.GetBytes(chunk.Content);
        foreach (var highlight in chunk.Highlights)
        {
            if (highlight.End > (ulong)content.Length || highlight.Start > highlight.End)
                throw new CorfedoAIToolException("ProtocolIncompatible", "A highlight lies outside its chunk.");
            var start = (int)highlight.Start; var last = Math.Max(start, (int)highlight.End - 1);
            var first = chunk.Lines.Start + (uint)content.AsSpan(0, start).Count((byte)'\n');
            yield return [first, first + (uint)content.AsSpan(start, last - start).Count((byte)'\n')];
        }
    }
    private static readonly IEqualityComparer<uint[]> LineComparer = EqualityComparer<uint[]>.Create((a, b) => a!.SequenceEqual(b!), x => HashCode.Combine(x[0], x[1]));
    private static LookupSymbol Symbol(CodeSymbol symbol, string? snippet) =>
        new(symbol.Name, Status(symbol.Kind), [symbol.Lines.Start, symbol.Lines.End], symbol.ParentId, snippet);
    // Matches whose declaration could not be read are left out; their repository is reported in incomplete.
    internal static SymbolLookupResult Lookup(CodeSymbolLookupPage page) => new(Status(page.Status),
        Nonempty(page.Matches.Where(match => match.Status == CodeReadStatus.Found)
            .GroupBy(match => (match.Repository, match.Revision)).Select(group => new SymbolRepository(group.Key.Repository, group.Key.Revision,
                Nonempty(group.GroupBy(match => match.Path!).Select(file => new SymbolFile(file.Key,
                    Nonempty(file.Select(match => Symbol(match.Symbol!, match.Snippet))))))))),
        Coverage(page.Repositories), Reasons(page.Execution, page.Repositories), Ignored(page.Scope),
        page.ScopeReduced, page.OutputTruncated, page.HasMore);

    internal static FileResult File(CodeFileResult value)
    {
        var status = Status(value.Status);
        if (value.Status != CodeReadStatus.Found || value.Lines is not { } lines || value.Bytes is not { } range)
            return new(status, value.Repository, value.Path, value.Revision, value.CurrentRevision);
        var length = value.Content.Length;
        var decoded = 0;
        var trimmed = false;
        var supported = true;
        while (decoded < length)
        {
            var outcome = Rune.DecodeFromUtf8(value.Content.AsSpan(decoded), out var rune, out var consumed);
            if (outcome == OperationStatus.NeedMoreData && length - decoded <= 3 && range.End < value.FileSizeBytes)
            { trimmed = true; break; }
            if (outcome != OperationStatus.Done || rune.Value == 0) { supported = false; break; }
            decoded += consumed;
        }
        // Trimmed bytes belong to one character on the last line, or start a new line after a kept line break.
        var lineBreak = decoded > 0 && value.Content[decoded - 1] == (byte)'\n';
        var endLine = !trimmed ? lines.End : decoded == 0 ? lines.Start - 1 : lineBreak ? lines.End - 1 : lines.End;
        var partial = trimmed ? !lineBreak : value.LastLinePartial;
        var truncated = value.Truncated || trimmed;
        // A cut line is not continued: the next read starts after it, also when none of its characters fit.
        var last = partial && decoded == 0 ? lines.Start : endLine;
        return new(status, value.Repository, value.Path, value.Revision, null, value.Language, [lines.Start, endLine], value.LineCount,
            supported ? "utf-8" : "unsupported", supported ? Encoding.UTF8.GetString(value.Content, 0, decoded) : null,
            truncated, partial, truncated && last < value.LineCount ? last + 1 : null);
    }
    internal static TreeResult Tree(CodeTreePage page, string dir) => new(Status(page.Status), page.Revision, page.CurrentRevision, dir,
        Nonempty(page.Entries.Where(entry => entry.Directory).Select(entry => Relative(entry.Path, dir))),
        Nonempty(page.Entries.Where(entry => !entry.Directory).Select(entry => new TreeFile(Relative(entry.Path, dir), entry.SizeBytes))),
        Reasons(page.Execution), page.Continuation);
    private static string Relative(string path, string dir) => dir.Length > 0 && path.StartsWith(dir + "/", StringComparison.Ordinal) ? path[(dir.Length + 1)..] : path;
    internal static SymbolsResult Symbols(CodeSymbolPage page) => new(Status(page.Status), page.Revision, page.CurrentRevision,
        Nonempty(page.Symbols.Select(symbol => new FileSymbol(symbol.Id, symbol.Name, Status(symbol.Kind), [symbol.Lines.Start, symbol.Lines.End], symbol.ParentId))),
        Reasons(page.Execution), page.Continuation);
    internal static ChunksResult Chunks(CodeChunkResult result) => new(Status(result.Status), result.Revision, result.CurrentRevision,
        Nonempty(result.Chunks.Select(c => new Chunk([c.Lines.Start, c.Lines.End], [c.Bytes.Start, c.Bytes.End], c.Content))), result.Truncated, Reasons(result.Execution));
}
