# Corfedo with LlmTornado

This sample shows how to use a model from any provider that LlmTornado supports
to investigate repository code with Corfedo. `AsChatClient()` from
`LlmTornado.Microsoft.Extensions.AI` supplies the model as an `IChatClient`;
`UseFunctionInvocation()` executes the functions from `GetAITools()` and returns
their results to the model.

The sample verifies the Corfedo API-key connection before calling the model. Its
instructions ask the model to cite paths, revisions and line ranges, read files by
repository and path and report partial coverage. Pass an investigation question as arguments; without a
question it looks for repository authorization code.

## Configuration

| Environment variable | Value |
| --- | --- |
| `CORFEDO_API_KEY_FILE` | Path to an operator-generated API-key JSON file. |
| `LLMTORNADO_PROVIDER` | An LlmTornado provider name, such as `OpenAi`, `Anthropic`, `Google`, `Mistral` or `Groq`. |
| `LLMTORNADO_API_KEY` | The provider's API key. |
| `LLMTORNADO_MODEL` | A model of that provider that supports tool calling. |

## Run

From the SDK repository root, run `dotnet run --file dev/PreparePackage.cs`.
Set `package_dir` to the printed package directory and `version` to its directory
name. You can also use an exact released version and its configured NuGet feed.

```sh
dotnet restore samples/Corfedo.LlmTornado.Sample \
  -p:CorfedoClientVersion="$version" \
  --source "$package_dir" \
  --source https://api.nuget.org/v3/index.json

dotnet run --project samples/Corfedo.LlmTornado.Sample \
  --no-restore \
  -p:CorfedoClientVersion="$version" \
  -- 'Find where repository authorization is enforced'
```

Ctrl+C cancels the investigation; it also has a three-minute timeout.
Repository source, paths and tool results are sent to the configured model provider.
Use repositories you are permitted to send there.

Provider-adapter tests use scripted HTTP responses. Real inference has not been qualified.
