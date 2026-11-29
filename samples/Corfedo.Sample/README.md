# Search repository code with Corfedo

This sample shows how to authenticate a API-key client and search indexed code
with the framework-independent Corfedo SDK. It prints matching paths and
matched source chunks, together with status and coverage information. Each hit includes its
repository, path and revision, which `client.Code` reads accept directly.

Set `CORFEDO_API_KEY_FILE` to the operator-generated API-key JSON file, which includes the HTTPS API URL.
Issuer and workspace information are discovered automatically.

From the SDK repository root, prepare packages with
`dotnet run --file dev/PreparePackage.cs`. Set `package_dir` to the printed package
directory and `version` to its directory name, then run:

```sh
dotnet restore samples/Corfedo.Sample \
  -p:CorfedoClientVersion="$version" \
  --source "$package_dir" \
  --source https://api.nuget.org/v3/index.json

dotnet run --project samples/Corfedo.Sample \
  --no-restore \
  -p:CorfedoClientVersion="$version" \
  -- 'where are search requests parsed'
```

The arguments are the search query; without arguments the sample uses
`where are search requests parsed`. Words are ranked by relevance; `"…"` matches an
exact phrase and `/…/` a regular expression, for example
`'"SearchCode" OR /Parse\w+Query/'`. It fetches one page of up to ten hits. To fetch another page,
set `request.Continuation` to the returned `page.Continuation` and repeat the
search. Retain coverage and status information rather than treating a partial
or unavailable page as an empty complete result.

Ctrl+C cancels the request; the sample also has a three-minute timeout.
