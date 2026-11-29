using System.Text.Json;
using Corfedo.Client;
using Corfedo.Client.Models;
using Corfedo.Client.Serialization;
using Corfedo.Client.Tests;

var search = new SearchCode
{
    Query = "\"search\" OR /Search\\w+/",
    Scope = new() { Repositories = [new RepositoryIdSelector { RepositoryId = long.MaxValue }] }
};
var roundtrip = CorfedoWire.ParseSearchCode(CorfedoWire.Serialize(search));
if (roundtrip.Query != search.Query || roundtrip.Scope!.Repositories![0] is not RepositoryIdSelector { RepositoryId: long.MaxValue })
    throw new Exception("Search roundtrip failed.");
var later = CorfedoWire.ParseCodeSearchPage("{\"status\":\"futureSuccess\",\"results\":[{\"kind\":\"commit\"}]}"u8.ToArray());
if (later.Status.Label != "futureSuccess" || later.Status.Known is not null || later.Results[0] is not UnknownCodeSearchResult { Kind: "commit" })
    throw new Exception("Open response values were not kept.");
if (!System.Text.Encoding.UTF8.GetString(CorfedoWire.Serialize(later)).Contains("\"status\":\"futureSuccess\"", StringComparison.Ordinal))
    throw new Exception("An unknown label was not written back.");

var handler = new ScriptedHandler((request, _) => Task.FromResult(Fixtures.Response(request.RequestUri!.AbsolutePath switch
{
    "/api/v1/connection" => Fixtures.Connection(),
    "/api/v1/search" => CorfedoWire.Serialize(new CodeSearchPage { Status = CodeSearchStatus.Partial, Continuation = "cursor" }),
    "/api/v1/code/file" => CorfedoWire.Serialize(new CodeFileResult
    {
        Repository = Fixtures.Repository, Path = Fixtures.Path, Revision = Fixtures.Revision, Status = CodeReadStatus.Found, Content = [65, 66],
        Bytes = new() { Start = 0, End = 2 }, Lines = new() { Start = 1, End = 1 }, LineCount = 1, FileSizeBytes = 2
    }),
    _ => throw new Exception("Unknown route.")
})));
using var client = new CorfedoClient(Fixtures.Binding.ApiBaseUri, new Credential(), new(), handler);
var page = await client.Search.SearchAsync(search);
if (page.Status != CodeSearchStatus.Partial || page.Continuation != "cursor") throw new Exception("Partial metadata was lost.");
var file = await client.Code.ReadFileAsync(new() { Repository = Fixtures.Repository, Path = Fixtures.Path, Lines = new() { Start = 1 } });
if (file.Content.Length != 2 || file.Revision != Fixtures.Revision || file.Lines!.End != 1) throw new Exception("Path-addressed read failed.");
Console.WriteLine("Native smoke passed: source-generated JSON, selector unions, open response values, int64 identities, path-addressed reads, partial results and scripted HTTP.");
await AuthScenarios.ApiKeyAsync();
await AuthScenarios.ApiKeyRenewalAsync();
await AuthScenarios.HumanAsync();
await AuthScenarios.HumanAsync(discover: true);
await AuthScenarios.SuppliedAsync();
await AuthScenarios.RefreshAsync();
await AuthScenarios.RefreshFailureAsync();
Console.WriteLine("Native authentication passed: signed api-key assertions/renewal and human PKCE/dynamic-loopback credential acquisition.");
