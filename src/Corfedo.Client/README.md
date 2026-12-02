# Corfedo.Client

[![CI](https://github.com/corfedo/corfedo-dotnet-sdk/actions/workflows/ci.yml/badge.svg)](https://github.com/corfedo/corfedo-dotnet-sdk/actions/workflows/ci.yml)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4.svg)](https://dotnet.microsoft.com/)
[![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/LICENSE)
[![Documentation](https://img.shields.io/badge/docs-docs.corfedo.ai-783B56.svg)](https://docs.corfedo.ai/connect/sdks/dotnet/)

**Search and read code across every repository your Corfedo workspace indexes, and ask Corfedo AI, from .NET.**

[Corfedo](https://corfedo.ai) is a self-hosted code search and AI service. It indexes the repositories you choose
across your code hosts and answers searches and questions across them, for people and coding agents.
`Corfedo.Client` is the typed client for its public HTTP API: search code, read files, folders and symbols, see
dependencies and security findings, and ask Corfedo AI. Sign in with an API key or through the browser. It works with
NativeAOT and has no framework dependencies.

To give your own model Corfedo's tools, or to use Corfedo AI as an `IChatClient`, add
[Corfedo.Extensions.AI](https://www.nuget.org/packages/Corfedo.Extensions.AI).

## Install

```sh
dotnet add package Corfedo.Client
```

The package targets .NET 10.

## Quick start

In your Corfedo workspace, open **Connect** › **Manage connections**, select **Create API key** with the **Search and
read code** permission and download its key file, which holds the address of your Corfedo API ([API keys](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/docs/api-keys.md)).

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
[sample application](https://github.com/corfedo/corfedo-dotnet-sdk/tree/main/samples/Corfedo.Sample) also shows partial
results and how to read further pages.

## Sign in as a person

Local tools can sign a person in through the browser instead of using an API key:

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

Corfedo AI can also call functions your application runs, see
[client-owned tools](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/docs/integrations/client-owned-tools.md).

## Documentation

- [.NET SDK guide](https://docs.corfedo.ai/connect/sdks/dotnet/) on docs.corfedo.ai
- [Client behavior](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/docs/client.md): connection, sign-in,
  renewal, addressing, pages, wire format and AI runs
- [API keys](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/docs/api-keys.md) and
  [authentication discovery](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/docs/authentication-discovery.md)
- [Source and samples](https://github.com/corfedo/corfedo-dotnet-sdk) on GitHub, where
  [issues](https://github.com/corfedo/corfedo-dotnet-sdk/issues) are welcome

## Related packages

- [Corfedo.Extensions.AI](https://www.nuget.org/packages/Corfedo.Extensions.AI): Corfedo's read tools as `AIFunction`s
  and Corfedo AI as an `IChatClient`, for Microsoft.Extensions.AI, Semantic Kernel and Microsoft Agent Framework
- [corfedo on PyPI](https://pypi.org/project/corfedo/) and
  [@corfedo/client on npm](https://www.npmjs.com/package/@corfedo/client): the Python and TypeScript clients

## License

Apache-2.0, see [LICENSE](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/LICENSE) and
[NOTICE](https://github.com/corfedo/corfedo-dotnet-sdk/blob/main/NOTICE). The bundled API contract has its own notice
in `contracts/NOTICE`. Corfedo names, logos and brand assets are reserved and not covered by these licenses.
