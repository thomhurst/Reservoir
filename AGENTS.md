# Repository Guidelines

Follow `.editorconfig` and existing code conventions. Use TUnit for regression tests; cover concurrency and ownership boundaries when affected.

For C# changes, follow the [shared EditorConfig profile](https://github.com/thomhurst/editorconfig/blob/0cef31e579d76c43b19a02024e672c1d0173629c/.editorconfig) and [C# style guide](https://github.com/thomhurst/editorconfig/blob/0cef31e579d76c43b19a02024e672c1d0173629c/csharp.md). Always brace control-flow bodies and use one blank line between logical groups. Preserve supported language versions and local overrides.

Install [Curb](https://github.com/nullean/curb) with `dotnet tool install --global curb-cli` when needed. Use `curb format <changed-path>` to fix formatting and `curb check <changed-path>` to verify the result. Keep Roslyn build analysis enabled for rules that require compilation. If the shared references are unavailable, report that and use the local `.editorconfig`.

## Benchmark execution and local work

Run performance benchmarks locally when no other agent is working on the machine, because an idle local machine gives less noise than a shared hosted runner. When other agents are working, or you cannot confirm that they are not, run benchmarks on GitHub Actions `ubuntu-latest` runners instead. The idle check, local run settings, and evidence rules are in [issue-pr-loop § Local benchmarks](.agents/skills/issue-pr-loop/references/repository.md#local-benchmarks). This repository no longer requires the local Redis `performance` lock, including for local restores, builds, tests, or website builds. PR/issue ownership locks still apply.

Agent output outside a worktree (evidence, throwaway checkouts, downloaded tools) has fixed locations; never write to the repository's parent directory itself or to the main checkout. See [issue-pr-loop § Agent output locations](.agents/skills/issue-pr-loop/references/repository.md#agent-output-locations).

## Validation

- SDK: use the version in `global.json`. It rolls forward only to the latest patch in the selected feature band and excludes preview SDKs. CI setup reads this file directly.
- Restore/build: `dotnet restore Reservoir.slnx`, then `dotnet build Reservoir.slnx -c Release --no-restore` (warnings as errors).
- Tests: `dotnet test tests/Reservoir.Tests/Reservoir.Tests.csproj -c Release --no-build`; also run `tests/Reservoir.NetStandard.Tests/Reservoir.NetStandard.Tests.csproj` with the same options.
- Runtime coverage: CI runs the full suites on Linux x64/ARM64 and Windows x64, plus a bounded .NET Framework smoke on Windows. See [tests/README.md](tests/README.md) for coverage and local commands.
- Website: Node 24; run `npm ci` and `npm run build` from `website/`.
- Benchmarks: on an idle machine, run the A/B locally (see [Benchmark execution and local work](#benchmark-execution-and-local-work)). Otherwise use [Benchmark comparison](.github/workflows/benchmark-compare.yml) on `ubuntu-latest` with explicit baseline and candidate commit SHAs, relevant filters, and matching runtimes/job settings. Use [Benchmarks](.github/workflows/benchmarks.yml) for the full suite on `ubuntu-latest`.

For a bounded benchmark setup check and short measurement, run `gh workflow run benchmarks.yml --ref main -f 'filter=*.ObjectPoolBenchmarks.RentReturn' -f job=short`. The workflow validates both runtimes with `--job Dry` before measuring with `--job Short`; Dry output cannot establish performance or allocation guarantees. For the full suite, use `-f 'filter=*' -f job=short`. Never add `--apples` to these commands: BenchmarkDotNet 0.15.8 interacts with `OperationsPerInvoke` such that batched contention cases become effectively unbounded. See [reproduction details](website/docs/benchmarks.md#reproduce).

## Releasing

[Release Draft](.github/workflows/release-draft.yml) keeps one draft GitHub release for `main`, retargeted and its notes regenerated on every push. Its tag defaults to the next patch after the latest release tag, whatever the commit count; commit messages do not choose the version, so `+semver:` has no effect. Change the draft's tag to override the version; later pushes keep a higher version you set. Set it back to the suggestion (or lower) to return to the default. Publishing the draft runs [CI/CD](.github/workflows/ci-cd.yml) on the tag and pushes the package to NuGet.org; a prerelease tag such as `v2.0.0-beta.1` is marked as a GitHub prerelease. The package is attached to the release after publishing, so GitHub's immutable releases setting must stay off. The draft's notes end with a hidden `<!-- release-draft -->` marker that must stay; without it the next push creates a second draft. Agents never publish, edit, or delete releases.

Notes are generated from [.github/release.yml](.github/release.yml): label a PR `breaking` for Breaking Changes or `ignore-for-release` to leave it out; dependency PRs are grouped under Dependencies automatically.

## Performance Engineering

Throughput, latency, and zero allocation are primary goals; measured micro-optimizations are welcome. Warm `Rent`/`Return` and established hot paths must remain 0 B allocated with no Gen0 collections.

Every performance change, and every change that touches hot-path code under `src/` (including bug fixes and refactors), requires repeatable before/after Release benchmarks, run locally on an idle machine or on a GitHub Actions `ubuntu-latest` runner (see [Benchmark execution and local work](#benchmark-execution-and-local-work)). Run the baseline and candidate sequentially on the same machine with identical benchmark code and configuration; on GitHub Actions, run both in the same job, because separate jobs or workflow runs do not guarantee identical hardware. Local measurements taken while another agent is working, or that fail the idle check, are diagnostic only and cannot establish performance acceptance. Use BenchmarkDotNet allocation diagnostics; report Mean, Ratio, Allocated, and noise with both commit SHAs. For a GitHub Actions run, link the workflow run and artifacts; for a local run, state the CPU, OS, and runtime, and paste the result tables into the PR. Local machines and hosted runners can still be noisy: repeat inconclusive comparisons before claiming a gain. Inspect IL/JIT assembly when needed to explain results. Do not merge unproven gains or allocation/correctness regressions. Do not merge a statistically significant Mean regression in any benchmark unless the PR states the regression and justifies it (for example, a correctness fix with no faster alternative).

## Commits and PRs

Use Conventional Commits. PRs must explain motivation and impact, link relevant issues, and list validation. Include benchmark data for hot-path changes and screenshots for visible documentation updates. Run the library tests, and the website build when the website changes, locally before opening a PR; CI runs them again once the PR is ready.

Bundle open issues that overlap or touch similar functionality into one PR instead of opening one PR per issue, as long as the diff stays coherent and reviewable. Before starting an issue, search for such companions. Deliver each bundled issue in full, with its own tests and its own `Closes #<N>` line. Keep unrelated work in separate PRs. Details: [Related issues](.agents/skills/issue-pr-loop/SKILL.md#related-issues).

Changes that only edit documentation (including agent instructions and skills), code comments, or both can be pushed straight to `main` without a PR or review cycle, including when that bypasses the PR and status-check rules on `main`. Read the full diff first: every changed line must be documentation text or a comment. Comments that tools act on (such as `// @ts-ignore` or `// ReSharper disable`), docs-site code, configuration and dependencies, and workflow files are not included. Run the checks that cover the changed files first (for example the docs build, or a compile for XML doc comments), rebase on the latest `origin/main`, and never force-push. A change that also touches anything else goes through a PR.

Open every agent-created PR as a draft (`gh pr create --draft`). Build and test CI skips drafts, so review fixes do not spend CI runs. Mark the PR ready only after every required reviewer approves its current head and every finding is dispositioned, then arm auto-merge immediately with `pwsh scripts/Enable-AutoMerge.ps1 -Pr <N>`. Never arm a draft, and never call `gh pr merge --auto` directly. The lifecycle, required reviewers, and merge commands are in [issue-pr-loop § Draft review lifecycle](.agents/skills/issue-pr-loop/SKILL.md#draft-review-lifecycle) and its [repository guidance](.agents/skills/issue-pr-loop/references/repository.md#draft-review-lifecycle); follow them without starting the queue.

Every review cycle, check both review threads (`pulls/<N>/reviews`, `pulls/<N>/comments`, GraphQL `reviewThreads`) and PR conversation comments (`issues/<N>/comments`). Reviewers differ: Claude often posts its review as a conversation comment, while other agents use review threads. A finding on either surface needs a disposition before merge.

Resolve each PR review thread, whether a human or a bot opened it, as soon as you have dispositioned it: the fix is pushed to the PR head and your reply names the commit, or your reply pushes back on the finding with evidence. Leave a thread open only while it has no disposition. If the reviewer replies after your disposition, unresolve the thread and handle the reply.

## Autonomous self-improvement

Treat every problem you notice as work to act on, whether you find it while testing, developing, reading code, reviewing, or doing anything else. Examples include bugs, flaky or failing tests, incorrect docs, misleading comments, broken tooling, and gaps in these instructions.

- If the fix is trivial and low-risk, fix it as part of the current work and mention it in the PR description.
- If the fix is out of scope for the current work, raise a GitHub issue at the point you discover it so it can be fixed later. Include what you saw, where you saw it (file and line, command, or CI run), how to reproduce it, and the expected behavior. Search existing issues first, and add to a matching issue instead of opening a duplicate. Write it as [Writing issues](#writing-issues) describes.
- Do not ignore a problem because it existed before your change or is unrelated to it.

### Writing issues

Every issue must be understood by a reader who has never seen Reservoir, from its title and first paragraph alone. This matters most in another project's repository: its maintainers do not know our code, terms or constraints, and an issue they cannot follow gets ignored or closed.

- **Title:** the observed problem or the requested capability in that project's own API terms, for example "`BasicPublishAsync` rejects `ReadOnlyMemory<byte>` header values". No Reservoir names or shorthand.
- **Summary first:** open with two or three plain sentences: what happens, what you expected, and why a user of that project would care. Details come after.
- **Their vocabulary, not ours:** do not use Reservoir's internal type, component or decision names, or our own targets and budgets; say what the code does instead. Use the project's issue template when it has one.
- **Short sections:** Summary, Reproduction, Expected and actual, Environment (exact versions); for a feature, Proposal instead of Expected and actual. The reproduction is minimal and self-contained, never needs Reservoir, and source links are pinned to the tag you checked.
- **One ask, stated once:** one problem per issue. End with a direct question or request, not a menu of options.
- **Cut what the maintainer does not need to act:** investigation narrative, hedging, our workarounds, local paths, worktree names, internal CI details. Mention Reservoir once, at the end, with a link to the tracking issue.
- **Check before filing:** search the project's open and closed issues, and its `main` branch and unreleased release notes, not only the version we use.
- **Reread as the maintainer:** could they tell within 30 seconds what is wrong and what you are asking? If a maintainer says an issue is unclear, rewrite the body in place, then reply with a short plain summary.

When a parked intermittent failure recurs, link the failing run on its issue and remove `on-hold` so the [issue/PR loop](.agents/skills/issue-pr-loop/SKILL.md) can pick it up again.
