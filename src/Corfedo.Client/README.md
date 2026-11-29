# Corfedo.Client

Typed .NET client for the public HTTP API of [Corfedo](https://corfedo.ai), the self-hosted code search and AI
service: code search, file, tree and symbol reads, saved contexts, dependency and security reads, Corfedo AI runs,
and API-key or browser sign-in. NativeAOT-compatible, no framework dependencies.

```csharp
using Corfedo.Client;
using Corfedo.Client.Models;

using var corfedo = await CorfedoClient.FromApiKeyFileAsync("/run/secrets/corfedo.key.json");

var page = await corfedo.Search.SearchAsync(new SearchCode { Query = "where are search requests parsed" });
foreach (var hit in page.Results.OfType<CodeFileSearchResult>())
    Console.WriteLine($"{hit.Repository} {hit.Path} @{hit.Revision}");
```

To give your own model Corfedo's tools, add
[Corfedo.Extensions.AI](https://www.nuget.org/packages/Corfedo.Extensions.AI).

- Guide: https://docs.corfedo.ai/connect/sdks/dotnet/
- Source, samples and client behavior: https://github.com/corfedo/corfedo-dotnet-sdk

Apache-2.0. Corfedo names, logos and brand assets are reserved.
