# Packed integration consumer qualification

Runs the existing integration tests, including actual provider adapters with scripted
HTTP responses, against exact packed Corfedo packages. No SDK project references are
used. The test assembly name retains access to the SDK's existing internal test seam;
the linked fixtures and test sources exercise the same scenarios as solution tests.

From the SDK repository root, prepare packages with
`dotnet run --file dev/PreparePackage.cs`. Set `package_dir` to the printed directory
and `version` to its exact directory name, then run:

```sh
dotnet restore tests/Corfedo.Extensions.AI.PackageTests -p:CorfedoClientVersion="$version" --source "$package_dir" --source https://api.nuget.org/v3/index.json
dotnet test tests/Corfedo.Extensions.AI.PackageTests --no-restore -c Release -p:CorfedoClientVersion="$version"
```

Restore records dependency locks for the selected package version. CI restores this
project after packing and runs it alongside provider sample builds.
The provider checks qualify MEAI/OpenAI, native SK, Agent Framework, OllamaSharp/MEAI
and LlmTornado/MEAI invocation with two correlated calls. They cover schemas, result JSON
and repository IDs beyond 2^53. They do not qualify the full streaming/multiple-turn
matrix or real inference. No external provider, server or credentials are required.
