# Corfedo with Semantic Kernel and OpenAI

This sample shows how to give an OpenAI model access to Corfedo code-search and
read tools through Semantic Kernel. `GetAITools()` supplies the functions;
`AsKernelFunction()` adds them to the `corfedo` plugin. The native OpenAI connector
chooses and invokes tools, then sends their results back to the model.

The sample verifies the Corfedo API-key connection before calling the model. Its
instructions ask the model to cite paths, revisions and line ranges, read files by
repository and path and report partial coverage. Pass an investigation question as arguments; without a
question it looks for repository authorization code.

## Configuration

| Environment variable | Value |
| --- | --- |
| `CORFEDO_API_KEY_FILE` | Path to an operator-generated API-key JSON file. |
| `OPENAI_API_KEY` | OpenAI API key. |
| `OPENAI_MODEL` | An OpenAI model that supports tool calling. |

## Run

From the SDK repository root, run `dotnet run --file dev/PreparePackage.cs`.
Set `package_dir` to the printed package directory and `version` to its directory
name. You can also use an exact released version and its configured NuGet feed.

```sh
dotnet restore samples/Corfedo.SemanticKernel.Sample \
  -p:CorfedoClientVersion="$version" \
  --source "$package_dir" \
  --source https://api.nuget.org/v3/index.json

dotnet run --project samples/Corfedo.SemanticKernel.Sample \
  --no-restore \
  -p:CorfedoClientVersion="$version" \
  -- 'Find where repository authorization is enforced'
```

Ctrl+C cancels the investigation; it also has a three-minute timeout.
Repository source, paths and tool results are sent to the configured model provider.
Use repositories you are permitted to send there. OpenAI calls may incur charges.

Provider-adapter tests use scripted HTTP responses. Real inference and provider
NativeAOT support have not been qualified.
