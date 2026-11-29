# Continuous integration

`workflows/ci.yml` validates the SDK on pushes to main and pull requests, on Linux x64 and macOS arm64. It restores
locked dependencies, tests the SDK, runs the NativeAOT smoke checks and builds separate consumers of a locally
prepared package.

`workflows/release.yml` runs for a `vVERSION` tag, or manually for an existing tag started from that tag. The build
job checks that the tag matches `Version.props`, tests, packs both packages once and records their revision, version
and checksums. The publish job runs in the `release` environment, whose required reviewers approve each release,
verifies those files, pushes them to nuget.org with Trusted Publishing and creates the GitHub release.
