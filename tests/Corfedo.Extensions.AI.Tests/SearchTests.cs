using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;
using Xunit;

namespace Corfedo.Extensions.AI.Tests;

public class SearchTests
{
    private static CodeFileSearchResult File(string path, CodeContentMatch? match = null) => new()
    { Repository = Fixtures.Repository, RepositoryId = 5, Path = path, Revision = Fixtures.Revision, ContentMatch = match };

    [Fact]
    public async Task SearchGroupsFilesByRepositoryRevisionWithMatchLinesCoverageAndContinuation()
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            Assert.EndsWith("/search", request.RequestUri!.AbsolutePath);
            var input = CorfedoWire.ParseSearchCode(await request.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal("repo:sample sym:Run", input.Query);
            Assert.Null(input.Options.MaxRangesPerHit); Assert.Null(input.Options.SnippetBytes);
            Assert.Null(input.Scope); Assert.Equal(2, input.Options.PageSize); Assert.Equal("in", input.Continuation);
            Assert.Null(input.Options.MaximumWorkUnits);
            return Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage
            {
                Status = CodeSearchStatus.Partial, Continuation = "out",
                Results = [File("src/a.cs", new() { Ranges = [new() { Start = 20, End = 23 }, new() { Start = 24, End = 27 }],
                    Chunks = [new() { Bytes = new() { Start = 20, End = 29 }, Lines = new() { Start = 3, End = 4 }, Content = "Run\nRun()",
                        Highlights = [new() { Start = 0, End = 3 }, new() { Start = 4, End = 7 }] }] }), File("src/b.cs")],
                Repositories = [new() { RepositoryId = 5, Repository = "github.com/corfedo/sample", State = SearchCoverageState.Partial,
                    PartialReasons = [SearchPartialReason.WorkLimit, SearchPartialReason.UnavailableArtifact] }],
                Scope = new() { IncludedCount = 1, Exclusions = [new() { Qualifier = "depends_on", Value = "library", Reason = ScopeExclusionReason.NotAnalysed, Repositories = 2 },
                    new() { Qualifier = "affected_by", Value = "CVE-1", Negated = true, Reason = ScopeExclusionReason.NoAccess, Repositories = 1 }] },
                Execution = new() { WorkUnits = 99, PartialReasons = [SearchPartialReason.WorkLimit] }, ScopeReduced = true, OutputTruncated = true,
                UnsearchedTexts = ["the of", "a"]
            }));
        });
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code"),
            "{\"query\":\"repo:sample sym:Run\",\"limit\":2,\"next\":\"in\"}");
        Assert.Equal("partial", result.GetProperty("status").GetString());
        Assert.Equal("out", result.GetProperty("next").GetString());
        Assert.Equal(["the of", "a"], result.GetProperty("notSearched").EnumerateArray().Select(t => t.GetString()));
        var members = result.EnumerateObject().Select(p => p.Name).ToList();
        Assert.Equal(members.IndexOf("next") - 1, members.IndexOf("notSearched"));
        Assert.Equal(["workLimit", "unavailableArtifact"], result.GetProperty("reasons").EnumerateArray().Select(r => r.GetString()));
        Assert.True(result.GetProperty("scopeReduced").GetBoolean()); Assert.True(result.GetProperty("truncated").GetBoolean());
        var repository = Assert.Single(result.GetProperty("repos").EnumerateArray());
        Assert.Equal(Fixtures.Repository, repository.GetProperty("repo").GetString());
        Assert.Equal(Fixtures.Revision, repository.GetProperty("revision").GetString());
        var files = repository.GetProperty("files").EnumerateArray().ToArray();
        Assert.Equal(["src/a.cs", "src/b.cs"], files.Select(file => file.GetProperty("path").GetString()));
        Assert.Equal([[3u, 3u], [4u, 4u]], files[0].GetProperty("lines").EnumerateArray().Select(lines => lines.EnumerateArray().Select(l => l.GetUInt32()).ToArray()));
        Assert.Equal("Run\nRun()", files[0].GetProperty("snippet").GetString());
        Assert.False(files[1].TryGetProperty("lines", out _)); Assert.False(files[1].TryGetProperty("snippet", out _));
        var incomplete = Assert.Single(result.GetProperty("incomplete").EnumerateArray());
        Assert.Equal("github.com/corfedo/sample", incomplete.GetProperty("repo").GetString());
        Assert.Equal("partial", incomplete.GetProperty("state").GetString());
        Assert.Equal("[{\"qualifier\":\"depends_on\",\"value\":\"library\",\"reason\":\"notAnalysed\",\"repos\":2},"
            + "{\"qualifier\":\"affected_by\",\"value\":\"CVE-1\",\"negated\":true,\"reason\":\"noAccess\",\"repos\":1}]",
            result.GetProperty("exclusions").GetRawText());
        Assert.DoesNotContain("workUnits", result.GetRawText()); Assert.DoesNotContain("repositoryId", result.GetRawText());
    }

    [Fact]
    public async Task SearchRendersSymbolAndRepositoryResults()
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            var input = CorfedoWire.ParseSearchCode(await request.Content!.ReadAsByteArrayAsync(ct));
            var symbols = input.Query == "type:symbol /Search(Code|Async)/";
            Assert.True(symbols || input.Query == "type:repo sample");
            return Fixtures.Response(CorfedoWire.Serialize(symbols
                ? new CodeSearchPage
                {
                    Status = CodeSearchStatus.Complete, ResultType = CodeResultType.Symbol,
                    Results = [
                        new CodeSymbolSearchResult { Repository = Fixtures.Repository, RepositoryId = 5, Revision = Fixtures.Revision, Status = CodeReadStatus.Found,
                            Path = "src/search.cs", Snippet = "Task SearchAsync()", Symbol = new() { Id = 7, Name = "SearchAsync", Kind = CodeSymbolKind.Method,
                                Bytes = new() { Start = 10, End = 40 }, Lines = new() { Start = 3, End = 5 }, ParentId = 2 } },
                        new CodeSymbolSearchResult { Repository = Fixtures.Repository, RepositoryId = 5, Revision = Fixtures.Revision, Status = CodeReadStatus.Unavailable }],
                    Scope = new() { Ignored = [new IgnoredRepositorySelection { Selector = new RepositoryRegexSelector { Pattern = "^none$" }, Excluded = false },
                        new IgnoredOrganizationSelection { Namespace = "acmee", Excluded = true }] }
                }
                : new CodeSearchPage
                {
                    Status = CodeSearchStatus.Complete, ResultType = CodeResultType.Repository,
                    Results = [new CodeRepositorySearchResult { RepositoryId = 5, Repository = "github.com/corfedo/sample" }]
                }));
        });
        var tool = ToolsFixture.Tool(client, "search_code");
        var symbols = await ToolsFixture.Invoke(tool, "{\"query\":\"type:symbol /Search(Code|Async)/\"}");
        Assert.False(symbols.TryGetProperty("next", out _)); Assert.False(symbols.TryGetProperty("notSearched", out _));
        var repository = Assert.Single(symbols.GetProperty("repos").EnumerateArray());
        Assert.Equal(Fixtures.Revision, repository.GetProperty("revision").GetString());
        var file = Assert.Single(repository.GetProperty("files").EnumerateArray());
        Assert.Equal("src/search.cs", file.GetProperty("path").GetString());
        var declaration = Assert.Single(file.GetProperty("symbols").EnumerateArray());
        Assert.Equal("SearchAsync", declaration.GetProperty("name").GetString());
        Assert.Equal("method", declaration.GetProperty("kind").GetString());
        Assert.Equal([3u, 5u], declaration.GetProperty("lines").EnumerateArray().Select(l => l.GetUInt32()));
        Assert.Equal(2u, declaration.GetProperty("parent").GetUInt32());
        Assert.Equal("Task SearchAsync()", declaration.GetProperty("snippet").GetString());
        Assert.False(declaration.TryGetProperty("id", out _)); Assert.False(declaration.TryGetProperty("status", out _));
        var ignored = symbols.GetProperty("ignored").EnumerateArray().ToArray();
        Assert.Equal(2, ignored.Length);
        Assert.Equal(("repo", "^none$"), (ignored[0].GetProperty("kind").GetString(), ignored[0].GetProperty("value").GetString()));
        Assert.Equal(("org", "acmee", true), (ignored[1].GetProperty("kind").GetString(), ignored[1].GetProperty("value").GetString(),
            ignored[1].GetProperty("excluded").GetBoolean()));

        var repositories = await ToolsFixture.Invoke(tool, "{\"query\":\"type:repo sample\"}");
        var named = Assert.Single(repositories.GetProperty("repos").EnumerateArray());
        Assert.Equal(["repo"], named.EnumerateObject().Select(p => p.Name));
        Assert.Equal("github.com/corfedo/sample", named.GetProperty("repo").GetString());
    }

    // Words are ranked, quoted text and slashes match exactly; the backend parses the query, so the tool sends it unchanged.
    [Fact]
    public async Task SearchSendsTheQueryUnchangedAndReturnsOnlyStatusHitsAndCoverage()
    {
        const string query = "where are retries configured \"MaxRetries\" OR /retr(y|ies)/ repo:sample";
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            Assert.EndsWith("/search", request.RequestUri!.AbsolutePath);
            var input = CorfedoWire.ParseSearchCode(await request.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal(query, input.Query);
            Assert.Null(input.Scope); Assert.Equal(5, input.Options.PageSize); Assert.Null(input.Continuation);
            return Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage
            {
                Status = CodeSearchStatus.Complete, Results = [File("src/retry/policy.cs")]
            }));
        });
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code"),
            """{"query":"where are retries configured \"MaxRetries\" OR /retr(y|ies)/ repo:sample","limit":5}""");
        Assert.Equal(["repos", "status"], result.EnumerateObject().Select(p => p.Name).Order());
        var file = Assert.Single(result.GetProperty("repos")[0].GetProperty("files").EnumerateArray());
        Assert.Equal(["path"], file.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task PagesAreNotShortenedAndNoAllPageFetchingOccurs()
    {
        var calls = 0;
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            calls++;
            var input = CorfedoWire.ParseSearchCode(await request.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal(1, input.Options.PageSize);
            Assert.Equal(calls == 1 ? null : "next", input.Continuation);
            return Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete,
                Results = [File("a", new() { Ranges = [new() { Start = 0, End = 1 }] })],
                Continuation = calls == 1 ? "next" : null }));
        });
        var tool = ToolsFixture.Tool(client, "search_code");
        var first = await ToolsFixture.Invoke(tool, "{\"query\":\"x\",\"limit\":1}"); Assert.Equal(1, calls);
        var second = await ToolsFixture.Invoke(tool, "{\"query\":\"x\",\"limit\":1,\"next\":\"next\"}"); Assert.Equal(2, calls);
        Assert.Equal("next", first.GetProperty("next").GetString()); Assert.False(second.TryGetProperty("next", out _));
    }

    [Theory]
    [InlineData(CodeSearchStatus.Complete, "complete")]
    [InlineData(CodeSearchStatus.Partial, "partial")]
    [InlineData(CodeSearchStatus.Unavailable, "unavailable")]
    public async Task EmptyResultsKeepStatus(CodeSearchStatus status, string expected)
    {
        using var client = await ToolsFixture.Open((_, _) => Task.FromResult(Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage { Status = status }))));
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code"), "{\"query\":\"x\"}");
        Assert.Equal(expected, result.GetProperty("status").GetString()); Assert.False(result.TryGetProperty("repos", out _));
    }

    // Values of a later platform version keep their labels; results of an unknown kind are left out, ignored entries keep their JSON.
    [Fact]
    public async Task UnknownLabelsAndKindsKeepTheirText()
    {
        using var client = await ToolsFixture.Open((_, _) => Task.FromResult(Fixtures.Response("""
            {"status":"degraded","results":[{"kind":"commit","sha":"abc"}],
             "repositories":[{"repositoryId":"2","repository":"github.com/corfedo/other","state":"paused","failure":"quota","partialReasons":["later"]}],
             "scope":{"ignored":[{"kind":"team","name":"payments","excluded":true}]}}
            """u8.ToArray())));
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "search_code"), "{\"query\":\"x\"}");
        Assert.Equal("degraded", result.GetProperty("status").GetString());
        Assert.False(result.TryGetProperty("repos", out _));
        var incomplete = Assert.Single(result.GetProperty("incomplete").EnumerateArray());
        Assert.Equal(("paused", "quota"), (incomplete.GetProperty("state").GetString(), incomplete.GetProperty("failure").GetString()));
        var ignored = Assert.Single(result.GetProperty("ignored").EnumerateArray());
        Assert.Equal(("team", """{"kind":"team","name":"payments","excluded":true}""", true),
            (ignored.GetProperty("kind").GetString(), ignored.GetProperty("value").GetString(), ignored.GetProperty("excluded").GetBoolean()));
    }
}
