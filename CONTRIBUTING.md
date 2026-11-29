# Contributing

The .NET SDK version is pinned in `global.json`.

```sh
dotnet restore Corfedo.Client.slnx --locked-mode
dotnet test Corfedo.Client.slnx --no-restore -c Release
dotnet publish tests/Corfedo.Client.AotSmoke -c Release -r linux-x64 -o artifacts/aot -p:NuGetLockFilePath=obj/aot-packages.lock.json
./artifacts/aot/Corfedo.Client.AotSmoke
```

Use the runtime identifier of your machine (`osx-arm64`, `linux-arm64`). Builds treat warnings as errors. Package
versions are central in `Directory.Packages.props`, and every project commits its `packages.lock.json`. After
changing a package reference or version, run `dotnet restore` without `--locked-mode` and commit the updated lock
files. CI restores in locked mode and fails on stale lock files.

The models in `src/Corfedo.Client/Models` are generated from `contracts/api-v1.json` by `dev/generate-contract.py`.
Change the contract and regenerate instead of editing generated files.

The package version is `<Version>` in `Version.props`. Releases are built from `v<Version>` tags.

Commit messages follow [Conventional Commits](https://www.conventionalcommits.org/en/v1.0.0/) as described in the
[organization contributing guide](https://github.com/corfedo/.github/blob/main/CONTRIBUTING.md#commit-messages).

Pull requests and security reports follow the same guide. Contributions are licensed under Apache-2.0, the license of this repository. No contributor license agreement is
required.

## Continuous integration and releases

`workflows/ci.yml` validates the SDK on pushes to main and pull requests, on Linux x64 and macOS arm64. It restores
locked dependencies, tests the SDK, runs the NativeAOT smoke checks and builds separate consumers of a locally
prepared package.

`workflows/release.yml` runs for a `vVERSION` tag, or manually for an existing tag started from that tag. The build
job checks that the tag matches `Version.props`, tests, packs both packages once and records their revision, version
and checksums. The publish job runs in the `release` environment, whose required reviewers approve each release,
verifies those files, pushes them to nuget.org with Trusted Publishing and creates the GitHub release.
