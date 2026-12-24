# Tralys.Tasks

What the packages do, and how to build and test: `README.md`. It is also the nuget.org page, so it stays
consumer-facing, and relative links break there. This file covers working in the repo.

## Check

- Warnings are errors. Never `dotnet test`; narrow a run with `-- --treenode-filter '/*/*/<Class>/<Test>'`.
- `dotnet csharpier format .` after `dotnet tool restore`.
- `dotnet publish tests/Tralys.Tasks.Aot.Smoke -c Release`, then run the published binary.
- The full check is the steps in `.github/workflows/ci.yml`.
- A public change fails the build (RS0016/RS0017) until `PublicAPI.Unshipped.txt` is updated:
  `dotnet format analyzers <csproj> --diagnostics RS0016 --severity warn`, then delete stale lines by hand.
- Every public member needs a `///` summary (CS1591 is an error in `src`).
- `samples/GameLoop.cs` is linked from the README and compiled into the tests, which hold it to `LoopContract`.

## Release

Give `CHANGELOG.md` a `## [version]` section, move every `PublicAPI.Unshipped.txt` entry into `PublicAPI.Shipped.txt`,
then push `v<version>` from `master` and move `VersionPrefix` in `Directory.Build.props` on to the next version.
`release.yml` runs CI with that version, publishes both packages to nuget.org and cuts the GitHub Release from the
section; a `-` in the tag makes a prerelease.
