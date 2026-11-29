# Continuous integration

`workflows/ci.yml` validates the SDK on pushes to main, pull requests and version tags, on Linux x64 and macOS
arm64. It restores locked dependencies, tests the SDK, runs the NativeAOT smoke checks and builds separate consumers
of a locally prepared package. Both targets pack the version in `Version.props` and upload the packages as a
workflow artifact.

A `vVERSION` tag, or a manual run with an existing `release_tag`, publishes after both targets pass. The publish job
runs in the `release` environment, checks the tagged revision, the package version and the checksums, pushes the
Linux-built packages to nuget.org with Trusted Publishing and creates the GitHub release.
