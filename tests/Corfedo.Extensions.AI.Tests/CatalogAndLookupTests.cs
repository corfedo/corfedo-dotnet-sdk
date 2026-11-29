using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;
using Xunit;

namespace Corfedo.Extensions.AI.Tests;

public class CatalogAndLookupTests
{
    [Fact]
    public async Task RepositoriesAndScopeExposeNamesOnly()
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                Assert.Equal("?limit=2&cursor=page%2Fone%2B%3D", request.RequestUri!.Query);
                return Fixtures.Response(CorfedoWire.Serialize(new RepositoryPage { NextCursor = "next/page+1=",
                    Repositories = [new() { RepositoryId = 1, Name = Fixtures.Repository, Revision = Fixtures.Revision }, new() { RepositoryId = 2, Name = "github.com/corfedo/empty" }] }));
            }
            var args = CorfedoWire.ParseLookupScopeNames(await request.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal(ScopeNameTarget.All, args.Target); Assert.Equal("s", args.Prefix); Assert.Equal(20, args.Limit);
            return Fixtures.Response(CorfedoWire.Serialize(new ScopeNameSuggestions { Matches = [new RepositoryNameSuggestion
                { RepositoryId = long.MaxValue, Name = "github.com/corfedo/sample", Provider = "git", ForgeHost = "secret.example" },
                new ContextNameSuggestion { ContextId = Guid.NewGuid(), Owner = ContextOwner.Personal, Name = "service" }] }));
        });
        var repos = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "list_repositories"), "{\"limit\":2,\"next\":\"page/one+=\"}");
        Assert.Equal("next/page+1=", repos.GetProperty("next").GetString());
        var listed = repos.GetProperty("repos").EnumerateArray().ToArray();
        Assert.Equal(Fixtures.Repository, listed[0].GetProperty("name").GetString()); Assert.Equal(Fixtures.Revision, listed[0].GetProperty("revision").GetString());
        Assert.Equal(["name"], listed[1].EnumerateObject().Select(p => p.Name));
        var scope = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "lookup_scope"), "{\"prefix\":\"s\"}");
        Assert.Equal(["name"], scope.GetProperty("repos")[0].EnumerateObject().Select(p => p.Name));
        Assert.Equal("github.com/corfedo/sample", scope.GetProperty("repos")[0].GetProperty("name").GetString());
        Assert.Equal(["name"], scope.GetProperty("contexts")[0].EnumerateObject().Select(p => p.Name));
        Assert.DoesNotContain("secret.example", scope.GetRawText());
    }

    [Fact]
    public async Task ScopeLookupListsOwnersWithTheirRepositoryCount()
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            var args = CorfedoWire.ParseLookupScopeNames(await request.Content!.ReadAsByteArrayAsync(ct));
            Assert.Equal(ScopeNameTarget.Owners, args.Target); Assert.Equal("ac", args.Prefix);
            return Fixtures.Response(CorfedoWire.Serialize(new ScopeNameSuggestions { Matches = [new OwnerNameSuggestion { Name = "acme", RepositoryCount = 12 }] }));
        });
        var scope = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "lookup_scope"), "{\"prefix\":\"ac\",\"target\":\"owners\"}");
        Assert.Equal("{\"owners\":[{\"name\":\"acme\",\"repositoryCount\":12}]}", scope.GetRawText());
    }

    [Fact]
    public async Task SymbolLookupGroupsReadableMatchesAndReportsTheRestAsIncomplete()
    {
        using var client = await ToolsFixture.Open(async (request, ct) =>
        {
            var bytes = await request.Content!.ReadAsByteArrayAsync(ct);
            if (request.RequestUri!.AbsolutePath.EndsWith("lookup", StringComparison.Ordinal))
            {
                var args = CorfedoWire.ParseLookupCodeSymbols(bytes); Assert.Equal(SymbolNameMatch.Contains, args.Match); Assert.False(args.CaseSensitive);
                Assert.Equal(CodeDeclarationKind.Class, args.Kind); Assert.Equal(7, args.Options.PageSize);
                Assert.Equal("sample", Assert.IsType<RepositoryNameSelector>(args.Scope!.Repositories!.Single()).Name);
                return Fixtures.Response(CorfedoWire.Serialize(new CodeSymbolLookupPage { Status = CodeSearchStatus.Partial, HasMore = true,
                    Matches = [
                        new() { Repository = Fixtures.Repository, RepositoryId = 1, Revision = Fixtures.Revision, Path = Fixtures.Path, Status = CodeReadStatus.Found,
                            Snippet = "class Runner", Symbol = new() { Id = 4, Name = "Runner", Kind = CodeSymbolKind.Class, Bytes = new() { Start = 0, End = 12 }, Lines = new() { Start = 2, End = 9 } } },
                        new() { Repository = "github.com/corfedo/other", RepositoryId = 2, Revision = Fixtures.Revision, Status = CodeReadStatus.Unavailable }],
                    Repositories = [new() { RepositoryId = 2, Repository = "github.com/corfedo/other", State = SearchCoverageState.Unavailable, Failure = SearchCoverageFailure.Unauthorized }],
                    Scope = new() { IncludedCount = 2 },
                    Execution = new() { WorkUnits = 1, PartialReasons = [SearchPartialReason.Deadline] } }));
            }
            var completion = CorfedoWire.ParseCompleteCode(bytes); Assert.Equal(CodeCompletionField.Symbol, completion.Field); Assert.Equal("Run", completion.Prefix);
            Assert.True(completion.CaseSensitive); Assert.Equal(20, completion.Limit);
            return Fixtures.Response(CorfedoWire.Serialize(new CodeCompletions { Status = CodeSearchStatus.Partial, HasMore = true,
                ScopeReduced = true, OutputTruncated = true, Suggestions = ["Runner", "Running"], Execution = new() { WorkUnits = 1, PartialReasons = [SearchPartialReason.WorkLimit] } }));
        });
        var lookup = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "lookup_symbols"), "{\"name\":\"Runner\",\"match\":\"contains\",\"kind\":\"class\",\"caseSensitive\":false,\"repos\":[\"sample\"],\"limit\":7}");
        Assert.True(lookup.GetProperty("more").GetBoolean());
        var repository = Assert.Single(lookup.GetProperty("repos").EnumerateArray());
        Assert.Equal(Fixtures.Repository, repository.GetProperty("repo").GetString()); Assert.Equal(Fixtures.Revision, repository.GetProperty("revision").GetString());
        var file = Assert.Single(repository.GetProperty("files").EnumerateArray());
        Assert.Equal(Fixtures.Path, file.GetProperty("path").GetString());
        var symbol = Assert.Single(file.GetProperty("symbols").EnumerateArray());
        Assert.Equal([2u, 9u], symbol.GetProperty("lines").EnumerateArray().Select(l => l.GetUInt32()));
        var incomplete = Assert.Single(lookup.GetProperty("incomplete").EnumerateArray());
        Assert.Equal("github.com/corfedo/other", incomplete.GetProperty("repo").GetString());
        Assert.Equal("unauthorized", incomplete.GetProperty("failure").GetString());
        var completions = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "complete_code"), "{\"field\":\"symbol\",\"prefix\":\"Run\"}");
        Assert.Equal(["Runner", "Running"], completions.GetProperty("suggestions").EnumerateArray().Select(e => e.GetString()));
        Assert.True(completions.GetProperty("more").GetBoolean()); Assert.True(completions.GetProperty("scopeReduced").GetBoolean());
    }

    [Fact]
    public async Task DiagnosticsAreExplicitAndDoNotExposeCredentials()
    {
        using var client = await ToolsFixture.Open((_, _) => throw new Exception("Unknown read"));
        var result = await ToolsFixture.Invoke(ToolsFixture.Tool(client, "connection_info"));
        Assert.Equal(Fixtures.Binding.ClientConnectionId, result.GetProperty("connection").GetGuid()); Assert.DoesNotContain("opaque", result.GetRawText());
    }
}
