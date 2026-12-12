# Runtime coverage

CI runs both library test suites on Windows x64, Linux x64, and Linux ARM64 (`ubuntu-24.04-arm`). `Reservoir.Tests` runs against the net8.0 and net10.0 assets. The tests cover concurrent rent, return, clear, and dispose operations, cancellation sources, and lease ownership. They verify that copied or stale leases cannot release a replacement rental and that manual and scoped rentals share one `MaximumRetained` limit on idle objects, including in specialized collection pools.

`BenchmarkDocsTests` check a PowerShell script. They compile only into the net10.0 build of `Reservoir.Tests` and run once per matrix job.

`Reservoir.NetStandard.Tests` remains a full TUnit suite consuming the netstandard2.0 asset on .NET 8. It validates that asset on a modern runtime, including runtime API discovery; it does not emulate older runtime collection layouts.

`Reservoir.Legacy.Tests` is a standalone net48 consumer forced to reference the netstandard2.0 assembly. The Windows job executes it on the runner's installed .NET Framework 4.8 family runtime with a two-minute step timeout. The executable verifies that it actually loaded .NET Framework and the netstandard2.0 Reservoir asset, and prints the runtime version.

The legacy smoke covers:

- Dictionary, HashSet, Queue, Stack, and List reset and reference reuse.
- Real .NET Framework private backing arrays when `EnsureCapacity` is absent. Small returned collections preserve capacity; oversized collections are rejected even after their Count becomes zero.
- Explicit custom destruction through generic and runtime-policy pools, plus scoped reset and clear.
- Missing `CancellationTokenSource.TryReset`: both manual and scoped returns permanently dispose sources, fresh rentals are not canceled, linked cancellation propagates, and returning a linked source unregisters the upstream callback.

This is selected compatibility coverage, not a claim that every .NET Standard 2.0-compatible runtime or patch has been tested. The legacy smoke is separate because the current TUnit runner targets modern .NET.

`Reservoir.Package.Consumer` compiles a netstandard2.0 fixture against the packed package. `Reservoir.Package.Tests` loads that already compiled fixture with the net8.0 and net10.0 package assets. The tests verify implicit and explicit base-interface cleanup, mutable state through generic/runtime pools and direct constrained calls, inherited modern defaults, and the single declaring interface for `Destroy`. Package validation also checks API compatibility between the package's target frameworks. This covers consumers rebuilt for the unified contract; old netstandard2.0 binaries require the documented breaking migration.

The package suite also opens `RESERVOIR_PACKAGE_PATH` and checks that all three runtime assemblies and XML documentation files are present, with no obsolete `contentFiles/` or `buildTransitive/` entries. Run the package checks locally after the solution build:

```powershell
$version = ./build/Get-PackageVersion.ps1
$packageSource = Join-Path $PWD 'artifacts/packages'
dotnet pack src/Reservoir/Reservoir.csproj -c Release -o $packageSource -p:PackageVersion=$version -p:Version=$version
dotnet build tests/Reservoir.Package.Consumer/Reservoir.Package.Consumer.csproj -c Release -p:ReservoirPackageVersion=$version -p:RestoreAdditionalProjectSources=$packageSource
$env:RESERVOIR_PACKAGE_PATH = Join-Path $packageSource "Reservoir.$version.nupkg"
dotnet test tests/Reservoir.Package.Tests/Reservoir.Package.Tests.csproj -c Release -p:ReservoirPackageVersion=$version -p:RestoreAdditionalProjectSources=$packageSource
```

From the repository root on Windows:

```powershell
dotnet restore Reservoir.slnx
dotnet build Reservoir.slnx -c Release --no-restore
dotnet test tests/Reservoir.Tests/Reservoir.Tests.csproj -c Release --no-build
dotnet test tests/Reservoir.NetStandard.Tests/Reservoir.NetStandard.Tests.csproj -c Release --no-build
./tests/Reservoir.Legacy.Tests/bin/Release/net48/Reservoir.Legacy.Tests.exe
```

Linux builds the legacy consumer using reference assemblies but executes only the modern TUnit suites. CI's ARM64 job validates that its host is ARM64 and prints `dotnet --info` so architecture and runtime versions remain visible in the run logs.

## Mutation testing

[Mutato](https://mutato.dev) checks whether the `Reservoir.Tests` suite detects small changes to the library. `.mutato/config.json` holds the settings, and the tool manifest pins its version. From the repository root:

```powershell
dotnet tool restore
dotnet mutato
```

The run builds in Release, as CI does, and writes an HTML report to `.mutato/reports/` (ignored by git). To check only the code a branch changes, add `--since origin/main`.

The configuration leaves out `BenchmarkDocsTests`, which start processes and write files but exercise no library code. Mutato's default ReadyToRun precompile step stays on: the zero-allocation tests pass at baseline with it since [#246](https://github.com/thomhurst/Reservoir/pull/246) fixed the policy boxing ([#234](https://github.com/thomhurst/Reservoir/issues/234)).

[Mutation testing](../.github/workflows/mutation-testing.yml) runs Mutato on `ubuntu-latest`:

- Every Sunday at 05:00 UTC, and on manual dispatch, it mutates the whole library and fails when the mutation score is below 80%. The score was 84.2% when this gate was added; runs vary by about one point.
- On a ready pull request that changes `src/`, the Mutato configuration, or the workflow, it mutates only the changed code (`--since origin/main`) and reports the score in the job summary without failing. A diff-scoped score covers few mutants, and most survivors here are equivalent performance heuristics, so review the survivors in the `mutation-report` artifact instead.
