using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Xunit;

namespace Corfedo.Client.Tests;

public class SerializationTests
{
    [Fact]
    public void Property_specific_encoding_preserves_the_exported_contract()
    {
        var bytes = CorfedoWire.Serialize(new ReadCodeFile { Repository = Fixtures.Repository, Path = Fixtures.Path, Bytes = new() { Start = ulong.MaxValue - 1, End = ulong.MaxValue } });
        var json = Encoding.UTF8.GetString(bytes);
        Assert.Contains("\"start\":\"18446744073709551614\"", json);
        Assert.Equal(ulong.MaxValue, CorfedoWire.ParseReadCodeFile(bytes).Bytes!.End);
        var lines = Encoding.UTF8.GetString(CorfedoWire.Serialize(new ReadCodeFile { Repository = Fixtures.Repository, Path = Fixtures.Path, Lines = new() { Start = uint.MaxValue } }));
        Assert.Contains("\"lines\":{\"start\":4294967295}", lines);
        var page = Encoding.UTF8.GetString(CorfedoWire.Serialize(new RepositoryPage { Repositories = [new() { RepositoryId = long.MaxValue, Name = Fixtures.Repository }] }));
        Assert.Contains("\"repositoryId\":\"9223372036854775807\"", page);
    }

    // Public models address code by repository name, path, directory and revision.
    [Fact]
    public void Models_carry_no_internal_identity()
    {
        string[] forbidden = ["Build", "BuildId", "Attempt", "Part", "Partition", "FileOrdinal", "SymbolOrdinal", "SnapshotRevision", "Evidence"];
        var models = typeof(CorfedoClient).Assembly.GetExportedTypes().Where(type => type.Namespace == "Corfedo.Client.Models").ToArray();
        Assert.Contains(models, type => type == typeof(ReadCodeFile));
        Assert.DoesNotContain(models, type => type.Name.Contains("Pin", StringComparison.Ordinal));
        Assert.Empty(models.SelectMany(type => type.GetProperties()).Where(property => forbidden.Contains(property.Name))
            .Select(property => property.DeclaringType!.Name + "." + property.Name));
    }

    [Fact]
    public void Omitted_scope_and_empty_selection_remain_distinct()
    {
        var omitted = CorfedoWire.ParseSearchCode("{\"query\":\"x\"}"u8.ToArray());
        var empty = CorfedoWire.ParseSearchCode("{\"query\":\"x\",\"scope\":{\"repositories\":[]}}"u8.ToArray());
        Assert.Null(omitted.Scope);
        Assert.Empty(empty.Scope!.Repositories!);
        Assert.Contains("\"repositories\":[]", Encoding.UTF8.GetString(CorfedoWire.Serialize(empty)));
    }

    [Fact]
    public void Request_semantics_reject_reversed_ranges_and_bad_page_sizes()
    {
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(new ReadCodeFile { Repository = Fixtures.Repository, Path = Fixtures.Path, Bytes = new() { Start = 2, End = 1 } }));
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(new ReadCodeFile { Repository = Fixtures.Repository, Path = Fixtures.Path, Lines = new() { Start = 1 }, Bytes = new() { Start = 0, End = 1 } }));
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(new ReadCodeFile { Repository = Fixtures.Repository, Path = Fixtures.Path, Lines = new() { Start = 0 } }));
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(new ReadCodeFile { Repository = Fixtures.Repository, Path = Fixtures.Path, Revision = "abc" }));
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(new ListCodeTree { Repository = Fixtures.Repository, Directory = "src/" }));
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(Fixtures.Search with { Options = new() { PageSize = 0 } }));
        Assert.Throws<JsonException>(() => CorfedoWire.ParseSearchCode("{\"query\":\" \"}"u8.ToArray()));
    }

    [Fact]
    public void Search_results_match_the_page_result_type()
    {
        var symbol = new CodeSymbolSearchResult { Repository = Fixtures.Repository, RepositoryId = 1, Path = Fixtures.Path, Revision = Fixtures.Revision, Status = CodeReadStatus.Found };
        var page = CorfedoWire.ParseCodeSearchPage(CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete, ResultType = CodeResultType.Symbol, Results = [symbol] }));
        Assert.IsType<CodeSymbolSearchResult>(Assert.Single(page.Results));
        Assert.Throws<JsonException>(() => CorfedoWire.ParseCodeSearchPage(CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete, Results = [symbol] })));
        var path = new CodeFileSearchResult { Repository = Fixtures.Repository, RepositoryId = 1, Path = "a", Revision = Fixtures.Revision, ContentMatch = new() { Ranges = [new() { Start = 0, End = 1 }] } };
        Assert.Throws<JsonException>(() => CorfedoWire.ParseCodeSearchPage(CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete, ResultType = CodeResultType.Path, Results = [path] })));
    }

    [Fact]
    public void Unsearched_texts_and_declaration_totals_are_read_from_the_wire()
    {
        var page = CorfedoWire.ParseCodeSearchPage("""
            {"status":"complete","resultType":"symbol","unsearchedTexts":["the of"],
             "declarationTotals":{"declarations":"18446744073709551615","complete":false,
              "repositories":[{"repositoryId":"2","repository":"github.com/corfedo/other","declarations":"3"}],
              "languages":[{"language":"C#","declarations":"3"}]}}
            """u8.ToArray());
        Assert.Equal(["the of"], page.UnsearchedTexts);
        var totals = page.DeclarationTotals!;
        Assert.Equal(ulong.MaxValue, totals.Declarations); Assert.False(totals.Complete);
        var repository = Assert.Single(totals.Repositories);
        Assert.Equal(2, repository.RepositoryId); Assert.Equal(3UL, repository.Declarations);
        Assert.Equal("C#", Assert.Single(totals.Languages).Language);
        var plain = CorfedoWire.ParseCodeSearchPage("{\"status\":\"complete\"}"u8.ToArray());
        Assert.Empty(plain.UnsearchedTexts); Assert.Null(plain.DeclarationTotals);
        Assert.Throws<JsonException>(() => CorfedoWire.ParseCodeSearchPage("""
            {"status":"complete","declarationTotals":{"declarations":"1","repositories":[{"repositoryId":"0","repository":"r","declarations":"1"}]}}
            """u8.ToArray()));
        Assert.Throws<JsonException>(() => CorfedoWire.ParseCodeSearchPage("""
            {"status":"complete","declarationTotals":{"declarations":"1","languages":[{"language":"C#","declarations":"01"}]}}
            """u8.ToArray()));
    }

    [Fact]
    public void Never_indexed_repositories_are_read_from_the_wire()
    {
        var page = CorfedoWire.ParseCodeSearchPage("""
            {"status":"partial","repositories":[{"repositoryId":"2","repository":"github.com/corfedo/other","state":"unavailable","failure":"notIndexed"}]}
            """u8.ToArray());
        Assert.Equal(SearchCoverageFailure.NotIndexed, Assert.Single(page.Repositories).Failure);
    }

    [Fact]
    public void The_scope_names_ignored_owners_and_counts_each_left_out_repository_once_per_reason()
    {
        var scope = CorfedoWire.ParseCodeSearchPage("""
            {"status":"complete","scope":{"ignored":[{"kind":"organization","namespace":"acmee","excluded":true}],
             "exclusionTotals":[{"qualifier":"affected_by","reason":"notAnalysed","repositories":1},{"qualifier":"affected_by","reason":"uncertain","repositories":2}]}}
            """u8.ToArray()).Scope!;
        Assert.Equal(new IgnoredOrganizationSelection { Namespace = "acmee", Excluded = true }, Assert.Single(scope.Ignored));
        Assert.Equal([("affected_by", (ScopeExclusionReason?)ScopeExclusionReason.NotAnalysed, 1), ("affected_by", ScopeExclusionReason.Uncertain, 2)],
            scope.ExclusionTotals.Select(x => (x.Qualifier, x.Reason.Known, x.Repositories)));
    }

    // Responses are open sets: a label or kind this version does not know is read, kept and written back as received.
    [Fact]
    public void Unknown_response_labels_and_kinds_are_kept_and_written_back()
    {
        var json = """
            {"status":"degraded","resultType":"commit","results":[{"kind":"commit","sha":"abc","lines":[1,2]}],
             "repositories":[{"repositoryId":"2","repository":"github.com/corfedo/other","state":"paused","failure":"quota"}],
             "scope":{"ignored":[{"kind":"team","name":"payments","excluded":true}]}}
            """;
        var page = CorfedoWire.ParseCodeSearchPage(Encoding.UTF8.GetBytes(json));
        Assert.Equal(("degraded", (CodeSearchStatus?)null), (page.Status.Label, page.Status.Known));
        Assert.Null(page.ResultType.Known);
        var result = Assert.IsType<UnknownCodeSearchResult>(Assert.Single(page.Results));
        Assert.Equal(("commit", "abc"), (result.Kind, result.Json.GetProperty("sha").GetString()));
        Assert.Equal(("paused", "quota"), (Assert.Single(page.Repositories).State.Label, page.Repositories[0].Failure.Label));
        Assert.Equal("team", Assert.IsType<UnknownIgnoredScopeEntry>(Assert.Single(page.Scope!.Ignored)).Kind);
        var written = JsonDocument.Parse(CorfedoWire.Serialize(page)).RootElement;
        Assert.Equal("degraded", written.GetProperty("status").GetString());
        Assert.Equal("""{"kind":"commit","sha":"abc","lines":[1,2]}""", written.GetProperty("results")[0].GetRawText());
        Assert.Equal("""{"kind":"team","name":"payments","excluded":true}""", written.GetProperty("scope").GetProperty("ignored")[0].GetRawText());
        // Known variants still write their kind.
        Assert.Equal("organization", JsonDocument.Parse(CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Complete,
            Scope = new() { Ignored = [new IgnoredOrganizationSelection { Namespace = "acme" }] } })).RootElement.GetProperty("scope").GetProperty("ignored")[0]
            .GetProperty("kind").GetString());
        // A union value still needs its kind, and an enum value a string label.
        Assert.Throws<JsonException>(() => CorfedoWire.ParseCodeSearchPage("""{"status":"complete","results":[{"sha":"abc"}]}"""u8.ToArray()));
        Assert.Throws<JsonException>(() => CorfedoWire.ParseCodeSearchPage("""{"status":1}"""u8.ToArray()));
    }

    // Requests are closed: an unknown enum label or selector kind is rejected, also when it came from a response.
    [Fact]
    public void Requests_reject_unknown_labels_and_kinds()
    {
        Assert.Throws<JsonException>(() => CorfedoWire.ParseSearchCode("""{"query":"a","scope":{"repositories":[{"kind":"team","name":"x"}]}}"""u8.ToArray()));
        Assert.Throws<JsonException>(() => CorfedoWire.ParseSearchCode("""{"query":"a","options":{"includeFacets":true}}"""u8.ToArray()));
        // Regex selectors appear only in responses.
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(Fixtures.Search with { Scope = new() { Repositories = [new RepositoryRegexSelector { Pattern = "x" }] } }));
        var unknown = new UnknownRepositorySelector("team", JsonDocument.Parse("""{"kind":"team","name":"x"}""").RootElement);
        Assert.Throws<JsonException>(() => CorfedoWire.Serialize(new SearchCode { Query = "a", Scope = new() { Repositories = [unknown] } }));
    }

    [Fact]
    public void Open_values_compare_by_label()
    {
        Open<CodeSearchStatus> partial = CodeSearchStatus.Partial;
        Assert.Equal(("partial", (CodeSearchStatus?)CodeSearchStatus.Partial), (partial.Label, partial.Known));
        Assert.Equal(partial, new Open<CodeSearchStatus>("partial"));
        Assert.True(partial == CodeSearchStatus.Partial);
        Assert.NotEqual(partial, new Open<CodeSearchStatus>("Partial"));
    }

    // An application's own source-generated context reads and writes SDK models as the wire does, without the SDK's options: open values and
    // unions carry their converters.
    [Fact]
    public void A_consumer_json_context_reads_and_writes_the_wire_form()
    {
        var json = """
            {"status":"degraded","resultType":"file","results":[{"kind":"commit","sha":"abc"},{"kind":"repository","repositoryId":"2","repository":"github.com/corfedo/web"}],
             "repositories":[{"repositoryId":"2","repository":"github.com/corfedo/web","state":"partial","failure":"none","partialReasons":["budget","paused"]}],
             "scope":{"ignored":[{"kind":"organization","namespace":"acme","excluded":true}]}}
            """;
        var page = JsonSerializer.Deserialize(json, ConsumerJson.Default.CodeSearchPage)!;
        Assert.Equal("degraded", page.Status.Label);
        Assert.Equal(["budget", "paused"], page.Repositories[0].PartialReasons.Select(x => x.Label));
        Assert.IsType<UnknownCodeSearchResult>(page.Results[0]);
        Assert.Equal("github.com/corfedo/web", Assert.IsType<CodeRepositorySearchResult>(page.Results[1]).Repository);
        var written = JsonDocument.Parse(JsonSerializer.Serialize(page, ConsumerJson.Default.CodeSearchPage)).RootElement;
        Assert.Equal("degraded", written.GetProperty("status").GetString());
        Assert.Equal("""["budget","paused"]""", written.GetProperty("repositories")[0].GetProperty("partialReasons").GetRawText());
        Assert.Equal("""{"kind":"commit","sha":"abc"}""", written.GetProperty("results")[0].GetRawText());
        Assert.Equal("repository", written.GetProperty("results")[1].GetProperty("kind").GetString());
        Assert.Equal("organization", written.GetProperty("scope").GetProperty("ignored")[0].GetProperty("kind").GetString());
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, UseStringEnumConverter = true,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CodeSearchPage))]
internal partial class ConsumerJson : JsonSerializerContext;
