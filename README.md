<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/images/corfedo-logo-dark.svg">
    <img src="docs/images/corfedo-logo-light.svg" alt="Corfedo" width="280">
  </picture>
</p>

<h1 align="center">Corfedo .NET SDK</h1>

<p align="center">
  <a href="https://github.com/corfedo/corfedo-dotnet-sdk/actions/workflows/ci.yml"><img src="https://github.com/corfedo/corfedo-dotnet-sdk/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://www.nuget.org/packages/Corfedo.Client"><img src="https://img.shields.io/nuget/v/Corfedo.Client.svg?label=Corfedo.Client" alt="Corfedo.Client on NuGet"></a>
  <a href="https://www.nuget.org/packages/Corfedo.Extensions.AI"><img src="https://img.shields.io/nuget/v/Corfedo.Extensions.AI.svg?label=Corfedo.Extensions.AI" alt="Corfedo.Extensions.AI on NuGet"></a>
  <a href="https://dotnet.microsoft.com/"><img src="https://img.shields.io/badge/.NET-10-512BD4.svg" alt=".NET 10"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-Apache--2.0-blue.svg" alt="License: Apache-2.0"></a>
  <a href="https://docs.corfedo.ai/connect/sdks/dotnet/"><img src="https://img.shields.io/badge/docs-docs.corfedo.ai-783B56.svg" alt="Documentation"></a>
</p>

<p align="center"><strong>Search and read code across every repository your Corfedo workspace indexes, and ask Corfedo AI, from .NET.</strong></p>

[Corfedo](https://corfedo.ai) is a self-hosted code search and AI service. It indexes the repositories you choose
across your code hosts and answers searches and questions across them, for people and coding agents.
This repository holds the .NET client for its public HTTP API:

| Package | What it gives you |
|---|---|
| [`Corfedo.Client`](https://www.nuget.org/packages/Corfedo.Client) | Typed, framework-neutral client: code search, file, tree and symbol reads, saved contexts, dependency and security reads, Corfedo AI runs, API-key and browser sign-in. NativeAOT-compatible. |
| [`Corfedo.Extensions.AI`](https://www.nuget.org/packages/Corfedo.Extensions.AI) | Corfedo's read tools as `AIFunction`s for your own models, and Corfedo AI as an `IChatClient` ([README](src/Corfedo.Extensions.AI/README.md)). Works with Microsoft.Extensions.AI, Semantic Kernel and Microsoft Agent Framework. |

## Install

```sh
dotnet add package Corfedo.Client
dotnet add package Corfedo.Extensions.AI   # for AI frameworks
dotnet add package Microsoft.Extensions.AI    # function-invocation middleware for the tools example
```

The packages target .NET 10.

## Quick start

In your Corfedo workspace, open **Connect** › **Manage connections**, select **Create API key** with the **Search and
read code** permission and download its key file, which holds the address of your Corfedo API ([API keys](docs/api-keys.md)).

```csharp
using Corfedo.Client;
using Corfedo.Client.Models;

using var corfedo = await CorfedoClient.FromApiKeyFileAsync("/run/secrets/corfedo.key.json");

var page = await corfedo.Search.SearchAsync(new SearchCode { Query = "where are search requests parsed" });
foreach (var hit in page.Results.OfType<CodeFileSearchResult>())
    Console.WriteLine($"{hit.Repository} {hit.Path} @{hit.Revision}");
```

Bare words find the most relevant files, text in double quotes matches exactly, `/…/` is a regular expression, and
filters such as `repo:`, `file:` and `lang:` narrow the search. The
[sample application](samples/Corfedo.Sample/README.md) also shows partial results and how to read further pages.

A person can sign in through the browser instead, for local tools:

```csharp
using Corfedo.Client;
using Corfedo.Client.Authentication;

var credentials = await CorfedoAuthentication.SignInAsync(new()
{
    ApiBaseUri = new Uri("https://corfedo.example.com/")
});
using var proofKey = credentials.ProofKey;   // you own this key and dispose it
using var corfedo = new CorfedoClient(credentials);
```

## Give your model Corfedo's tools

Your application keeps its model and its loop. Corfedo supplies read tools for search, files, trees and symbols:

```csharp
using Corfedo.Extensions.AI;
using Microsoft.Extensions.AI;

var tools = corfedo.GetAITools();
using var chat = existingModel.AsBuilder().UseFunctionInvocation().Build();
var response = await chat.GetResponseAsync("Find the indexing entrypoint", new() { Tools = [.. tools] });
```

Samples with real providers: [Microsoft.Extensions.AI / OpenAI](samples/Corfedo.MEAI.Sample),
[Semantic Kernel](samples/Corfedo.SemanticKernel.Sample),
[Microsoft Agent Framework](samples/Corfedo.AgentFramework.Sample),
[OllamaSharp](samples/Corfedo.OllamaSharp.Sample) and
[LlmTornado](samples/Corfedo.LlmTornado.Sample).

## Ask Corfedo AI

`corfedo.Ai` sends a message to Corfedo AI and streams its run. Corfedo keeps the conversation and answers with links
to the lines it used. Sending a message needs an API key with the **Search and read code** and **Ask Corfedo AI**
permissions. For browser sign-in, add `corfedo:ai:invoke` to `HumanAuthenticationOptions.Scopes` and keep
`corfedo:repositories:code:read` and `offline_access` in the list.

The example continues the setup above. Put `using Corfedo.Client.Models;` with your other imports.

```csharp
var run = corfedo.Ai.Stream(new() { Text = "How are failed payments retried?" });
await foreach (var item in run)
    if (item is AiTextDeltaEvent delta) Console.Write(delta.Text);   // provisional text
Console.WriteLine(run.Answer?.GetString());                          // the final Markdown answer
```

`CorfedoChatClient` offers the same as an `IChatClient`. Your own functions can join a run as
[client-owned tools](docs/integrations/client-owned-tools.md).

## Documentation

- [.NET SDK guide](https://docs.corfedo.ai/connect/sdks/dotnet/) on docs.corfedo.ai
- [Client behavior](docs/client.md): connection, sign-in, renewal, addressing, pages, wire format and AI runs
- [API keys](docs/api-keys.md) and [authentication discovery](docs/authentication-discovery.md)
- [Public API contract](contracts/api-v1.json) the models are generated from

## Related repositories

- [corfedo-python-sdk](https://github.com/corfedo/corfedo-python-sdk): Python client with LangChain and Pydantic AI integrations
- [corfedo-typescript-sdk](https://github.com/corfedo/corfedo-typescript-sdk): TypeScript client with Vercel AI SDK and LangChain.js integrations
- [corfedo-install](https://github.com/corfedo/corfedo-install): installer for self-hosted Corfedo on Docker or Kubernetes

## Development

```sh
dotnet restore Corfedo.Client.slnx --locked-mode
dotnet test Corfedo.Client.slnx --no-restore
dotnet publish tests/Corfedo.Client.AotSmoke -c Release -r osx-arm64 -o artifacts/aot -p:NuGetLockFilePath=obj/aot-packages.lock.json
./artifacts/aot/Corfedo.Client.AotSmoke
dotnet run --file dev/PreparePackage.cs   # local package for consumer tests
```

See [CONTRIBUTING.md](CONTRIBUTING.md). The package version is in `Version.props`, and a `vVERSION` tag publishes it
to nuget.org.

## License

Apache-2.0, see [LICENSE](LICENSE) and [NOTICE](NOTICE). The bundled API contract has its own notice in
[contracts/NOTICE](contracts/NOTICE). Corfedo names, logos and brand assets are reserved and not covered by these
licenses.
