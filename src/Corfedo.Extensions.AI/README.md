# Corfedo.Extensions.AI

Give the models and agents you already run Corfedo's read-only code tools, or use Corfedo AI as an `IChatClient`,
from .NET 10. Works with Microsoft.Extensions.AI, Semantic Kernel and Microsoft Agent Framework, and with NativeAOT.
Apache-2.0.

## Install

```sh
dotnet add package Corfedo.Extensions.AI
dotnet add package Microsoft.Extensions.AI    # UseFunctionInvocation for the example below
```

Create `corfedo` as in the [Corfedo.Client quick start](https://www.nuget.org/packages/Corfedo.Client). The
[guide](https://docs.corfedo.ai/connect/frameworks/microsoft-extensions-ai/) has more.

## Give your model Corfedo's tools

```csharp
using Corfedo.Extensions.AI;
using Microsoft.Extensions.AI;

// corfedo is a CorfedoClient you created and dispose.
// existingModel is your IChatClient.
var tools = corfedo.GetAITools();
using var chat = existingModel.AsBuilder().UseFunctionInvocation().Build();
var response = await chat.GetResponseAsync("Find the search implementation",
    new ChatOptions { Tools = [.. tools] }, cancellationToken);
```

You create and dispose the client and the model, and you run the loop. `ChatClientAgent` runs its own loop, so don't
add `UseFunctionInvocation` to a model you give it.

```csharp
var tools = corfedo.GetAITools(new()
{
    Groups = CorfedoAIToolGroups.Search | CorfedoAIToolGroups.Code,
    MaximumResultBytes = 512 * 1024
});
// Tools adds the named tools to the groups. With None, you get only the named tools.
var search = corfedo.GetAITools(new()
{
    Groups = CorfedoAIToolGroups.None,
    Tools = ["search_code", "read_file"]
});
```

| Group | Tools |
| --- | --- |
| `Search` | `search_code`, `lookup_symbols`, `complete_code` |
| `Code` | `read_file`, `list_tree`, `list_file_symbols`, `read_chunks` |
| `Catalog` | `list_repositories`, `lookup_scope` |
| `Diagnostics` | `connection_info` |

The default is `Search`, `Code` and `Catalog`. `MaximumResultBytes` is 512 KiB by default. A larger result fails with
a message that asks the model to narrow the request, and no part of it is returned.

`search_code` takes Corfedo's [search syntax](https://docs.corfedo.ai/reference/search-syntax/): words such as a
behavior description or identifiers are ranked by relevance, `"…"` is an exact phrase and `/…/` a regular expression,
uppercase `AND`, `OR` and `NOT` combine them, and filters such as `repo:`, `file:`, `lang:` and `sym:` narrow the
search, for example `"retry" OR /backoff\w*/ lang:csharp`. Optionally add `CorfedoAITools.Instructions` to the system
prompt so the model knows that masked credentials appear as a run of `*`.

The tools read with the access of the `CorfedoClient` you pass. Most of them match Corfedo's
[MCP tools](https://docs.corfedo.ai/connect/mcp/tools/). `read_chunks` is available only in the SDKs. A failed call throws `CorfedoAIToolException` with `Code`, `CorrelationId` and `RetryAfter`.

Search and symbol results carry `repo` and `path`, which `read_file` and `list_file_symbols` take directly.
`list_tree` takes `repo` and `dir`. The tools take no revision: they read the version of each repository that Corfedo
currently serves, and each result names that commit as `revision`. When a result returns `next`, call again with the
same arguments and `next` for the following page. If the version is no longer kept while you page through a listing, the next page answers
`stale` with `currentRevision`. Start the listing again.

## Use Corfedo AI as an `IChatClient`

`CorfedoChatClient` lets you use Corfedo AI as an `IChatClient`. Corfedo keeps the conversation, runs its own read
tools, and answers with the model and settings of the profile your administrator chose. The client needs the
`corfedo:ai:invoke` and `corfedo:repositories:code:read` scopes.

```csharp
using var chat = new CorfedoChatClient(corfedo).AsBuilder().UseFunctionInvocation().Build();
var first = await chat.GetResponseAsync("How are failed payments retried?");
var next = await chat.GetResponseAsync("Which services call that code?", new() { ConversationId = first.ConversationId });
```

What it accepts and returns:

- A call sends one new user message (text), or the results of the client tool calls
  of a pending turn. `ChatOptions.ConversationId` names the conversation; without it
  a call starts one, and the response carries its ID. `ChatClientAgent` sessions keep
  it.
- Answers come from the profile an administrator set for API access in **Settings** ›
  **Client access**. `ModelId` in a response names it. Setting `ChatOptions.ModelId` fails.
- `ChatOptions.Tools` functions are client tools the caller runs: the response ends
  with `FunctionCallContent` and `FinishReason.ToolCalls`, and the next call carries
  only `FunctionResultContent` with the conversation ID, as `UseFunctionInvocation`
  sends it. Corfedo runs its own tools. Their calls appear as `FunctionCallContent` for display only.
- `ChatOptions.ResponseFormat` with a JSON schema makes the answer that JSON value. A
  streaming call then yields the validated answer once, after the run completes.
- Sources, references, limits and which of Corfedo's tools it may use come from the
  `CorfedoChatOptions` that `ChatOptions.RawRepresentationFactory` returns. They apply
  only to a call that sends a user message, not to one that returns tool results. Defaults for every call go in the pipeline's options,
  for example `ConfigureOptions` or `ChatClientAgentOptions.ChatOptions`:

  ```csharp
  var answer = await chat.GetResponseAsync("Where are refunds validated?", new()
  {
      RawRepresentationFactory = _ => new CorfedoChatOptions
      {
          References = [new() { Kind = AiReferenceKind.Repository, Repository = "acme/payments" }],
          Limits = new() { ModelCallBudget = 8 }
      }
  });
  ```
- Other input fails with `CorfedoUnsupportedInputException` (code `unsupported_input`)
  naming it, before anything is sent: several messages without tool results, system
  or assistant messages, non-text content, sampling and generation options
  (temperature, top-p, maximum output tokens, instructions and the like), hosted
  tools, a `RawRepresentationFactory` returning another type, and
  `AdditionalProperties`.
- Use the response as the answer. Streamed text is for display and
  includes text of steps that end with tool calls, one `MessageId` per step. If text
  a streaming call already yielded is discarded by the run, the call fails with
  `CorfedoOutputDiscardedException`. The run continues. Use the run ID with `corfedo.Ai.GetRunAsync`
  to check it and read the answer once it finishes.
- A run that ends without an answer (a failure, a limit, an invalid structured
  answer or cancellation) fails the call with `CorfedoRunException` and its outcome.
- `ResponseId` is the run ID; `RawRepresentation` of the response and of the last
  streaming update is the ended `AiRunStream`, with the outcome, citation map and
  usage. `FinishReason.Length` marks a truncated answer.
- Cancelling a call ends its subscription, not the run. `CorfedoChatClient.CancelRunAsync`
  with the response's `ResponseId` cancels it.

The package version matches `Corfedo.Client`.
