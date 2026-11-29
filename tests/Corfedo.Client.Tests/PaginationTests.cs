using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Xunit;

namespace Corfedo.Client.Tests;

public sealed class PaginationTests
{
    [Fact]
    public async Task Traversal_snapshots_query_scope_and_options_and_preserves_partial_page()
    {
        var requests = new List<SearchCode>();
        var handler = new ScriptedHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get) return Fixtures.Response(Fixtures.Connection());
            requests.Add(CorfedoWire.ParseSearchCode(await request.Content!.ReadAsByteArrayAsync(ct)));
            return Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage
            {
                Status = CodeSearchStatus.Partial, Continuation = requests.Count == 1 ? "next" : null,
                ScopeReduced = true, OutputTruncated = true
            }));
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var repositories = new List<RepositorySelector> { new RepositoryIdSelector { RepositoryId = 7 } };
        var request = new SearchCode
        {
            Query = "original", Scope = new() { Repositories = repositories },
            Options = new() { PageSize = 3 }
        };
        var pages = client.Pages.SearchAsync(request);
        request.Query = "changed";
        repositories.Clear(); request.Options.PageSize = 99;
        var count = 0;
        await foreach (var page in pages)
        {
            count++;
            Assert.Equal(CodeSearchStatus.Partial, page.Status);
            Assert.True(page.ScopeReduced); Assert.True(page.OutputTruncated);
            page.Continuation = "consumer-change";
        }
        Assert.Equal(2, count);
        Assert.All(requests, sent =>
        {
            Assert.Equal("original", sent.Query);
            Assert.Equal(7, Assert.IsType<RepositoryIdSelector>(Assert.Single(sent.Scope!.Repositories!)).RepositoryId);
            Assert.Equal(3, sent.Options.PageSize);
        });
        Assert.Null(requests[0].Continuation); Assert.Equal("next", requests[1].Continuation);
    }

    [Fact]
    public async Task Symbol_search_traverses_its_pages_with_the_totals_on_each()
    {
        var requests = new List<SearchCode>();
        var handler = new ScriptedHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get) return Fixtures.Response(Fixtures.Connection());
            requests.Add(CorfedoWire.ParseSearchCode(await request.Content!.ReadAsByteArrayAsync(ct)));
            return Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage
            {
                Status = CodeSearchStatus.Complete, ResultType = CodeResultType.Symbol,
                Results = [new CodeSymbolSearchResult { Repository = Fixtures.Repository, RepositoryId = 1, Path = $"src/{requests.Count}.cs",
                    Revision = Fixtures.Revision, Status = CodeReadStatus.Found }],
                Continuation = requests.Count == 1 ? "symbols-2" : null,
                DeclarationTotals = new() { Declarations = 2, Complete = true }
            }));
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var pages = new List<CodeSearchPage>();
        await foreach (var page in client.Pages.SearchAsync(new() { Query = "type:symbol SearchAsync" })) pages.Add(page);
        Assert.Equal(["src/1.cs", "src/2.cs"], pages.Select(page => Assert.IsType<CodeSymbolSearchResult>(Assert.Single(page.Results)).Path));
        Assert.All(pages, page => Assert.Equal(2UL, page.DeclarationTotals!.Declarations));
        Assert.Equal([null, "symbols-2"], requests.Select(sent => sent.Continuation));
    }

    // A continuation whose build is no longer retained ends the traversal with a stale page carrying the current revision.
    [Fact]
    public async Task Tree_traversal_ends_with_a_stale_page()
    {
        var requests = new List<ListCodeTree>();
        var handler = new ScriptedHandler(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get) return Fixtures.Response(Fixtures.Connection());
            requests.Add(CorfedoWire.ParseListCodeTree(await request.Content!.ReadAsByteArrayAsync(ct)));
            return Fixtures.Response(CorfedoWire.Serialize(requests.Count == 1
                ? new CodeTreePage { Status = CodeReadStatus.Found, Repository = Fixtures.Repository, Revision = Fixtures.Revision,
                    Entries = [new() { Path = "src", Directory = true }], Continuation = "next" }
                : new CodeTreePage { Status = CodeReadStatus.Stale, Repository = Fixtures.Repository, CurrentRevision = "fedcba9876543210fedcba9876543210fedcba98" }));
        });
        using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
        var pages = new List<CodeTreePage>();
        await foreach (var page in client.Pages.TreeAsync(new() { Repository = Fixtures.Repository })) pages.Add(page);
        Assert.Equal([CodeReadStatus.Found, CodeReadStatus.Stale], pages.Select(page => page.Status));
        Assert.Empty(pages[1].Entries); Assert.Null(pages[1].Continuation);
        Assert.Equal("fedcba9876543210fedcba9876543210fedcba98", pages[1].CurrentRevision);
        Assert.Equal([null, "next"], requests.Select(sent => sent.Continuation));
    }

    [Fact]
    public async Task Cursor_cycles_and_page_limit_stop_without_fetching_an_extra_page()
    {
        foreach (var maximum in new[] { 1, 5 })
        {
            var calls = 0;
            var handler = new ScriptedHandler((request, _) =>
            {
                if (request.Method == HttpMethod.Get) return Task.FromResult(Fixtures.Response(Fixtures.Connection()));
                calls++;
                return Task.FromResult(Fixtures.Response(CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete, Continuation = "same" })));
            });
            using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
            var error = await Assert.ThrowsAsync<CorfedoClientException>(async () =>
            {
                await foreach (var _ in client.Pages.SearchAsync(Fixtures.Search, new() { MaximumPages = maximum })) { }
            });
            Assert.Equal(maximum == 1 ? CorfedoFailure.PaginationLimitReached : CorfedoFailure.ContinuationInvalid, error.Failure);
            Assert.Equal(maximum == 1 ? 1 : 2, calls);
        }
    }
}
