using Corfedo.Client;
using Corfedo.Client.Authentication;
using Corfedo.Client.Models;

using var cancellation = new CancellationTokenSource(TimeSpan.FromMinutes(3));
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
var ct = cancellation.Token;

// Operators provision an API key and generate its key file.
// The key file contains the API URL and connection binding.
using var client = await CorfedoClient.FromApiKeyFileAsync(Required("CORFEDO_API_KEY_FILE"));

// Check key access and show which workspace will be searched.
var connection = await client.Connection.GetAsync(ct);
Console.WriteLine($"Searching workspace {connection.TenantId}.");

// Words, such as a description or identifiers, are ranked by relevance; "…" matches
// an exact phrase and /…/ a regular expression. Filters such as repo: may be part of the text.
var query = args.Length == 0 ? "where are search requests parsed" : string.Join(" ", args);
var request = new SearchCode
{
    Query = query,
    Options = new SearchCodeOptions
    {
        PageSize = 10
    }
};

var page = await client.Search.SearchAsync(request, ct);
Console.WriteLine($"{page.Status}: {page.Results.Count} results");

foreach (var hit in page.Results.OfType<CodeFileSearchResult>())
{
    // Each hit carries its repository, path and revision for later Code reads.
    Console.WriteLine($"{hit.Repository} {hit.Path} @{hit.Revision}");
    foreach (var chunk in hit.ContentMatch?.Chunks ?? [])
    {
        Console.WriteLine($"  lines {chunk.Lines.Start}-{chunk.Lines.End}");
        Console.WriteLine(chunk.Content);
    }
    Console.WriteLine();
}

// An empty or partial page is not necessarily exhaustive. Keep coverage and
// continuation metadata when presenting results or requesting the next page.
if (page.ScopeReduced || page.OutputTruncated)
    Console.WriteLine($"Coverage reduced: {page.ScopeReduced}; output truncated: {page.OutputTruncated}");
if (page.Continuation is not null)
    Console.WriteLine("More results are available. Use the returned continuation to fetch the next page.");

static string Required(string name)
{
    var value = Environment.GetEnvironmentVariable(name);
    return !string.IsNullOrWhiteSpace(value)
        ? value
        : throw new InvalidOperationException($"Set {name}.");
}
