#!/usr/bin/env pwsh
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'AssertPrGreenChecks.ps1')

function New-CheckRun([string]$Name, [string]$Conclusion, [string]$Status = 'COMPLETED') {
    [pscustomobject]@{ name = $Name; status = $Status; conclusion = $Conclusion }
}

function New-TimedCheckRun([string]$Name, [string]$Conclusion, $StartedAt, [string]$Status = 'COMPLETED', [string]$Workflow = 'Claude Code Review', $CompletedAt = $null) {
    [pscustomobject]@{ name = $Name; status = $Status; conclusion = $Conclusion; startedAt = $StartedAt; completedAt = $CompletedAt; workflowName = $Workflow }
}

function New-StatusContext([string]$Context, [string]$State) {
    [pscustomobject]@{ context = $Context; state = $State }
}

$review = New-CheckRun 'claude-review' 'SUCCESS'
$ciPassed = New-CheckRun 'CI Passed' 'SUCCESS'
$draftAggregator = New-CheckRun "github.event_name == 'pull_request' && 'CI Passed' || 'CI Passed (draft)'" 'SKIPPED'

$cases = @(
    # Merge now: every check terminal and passing, and the required aggregator succeeded.
    @{
        Name = 'merge passes when the aggregator succeeded'
        Checks = @($review, $ciPassed, (New-CheckRun 'Publish' 'SKIPPED'))
        ForAutoMerge = $false
        Problems = @()
    },
    @{
        Name = 'merge fails when only the draft run skipped the aggregator'
        Checks = @($review, $draftAggregator, (New-CheckRun 'Pack' 'SKIPPED'))
        ForAutoMerge = $false
        Problems = @('CI Passed: required check has not succeeded')
    },
    @{
        Name = 'merge passes when a ready run succeeded beside a stale skipped draft run'
        Checks = @($review, $draftAggregator, (New-CheckRun 'Pack' 'SKIPPED'), $ciPassed)
        ForAutoMerge = $false
        Problems = @()
    },
    @{
        Name = 'merge fails on a skipped check that carries the required name'
        Checks = @($review, (New-CheckRun 'CI Passed' 'SKIPPED'))
        ForAutoMerge = $false
        Problems = @('CI Passed: required check has not succeeded')
    },
    @{
        Name = 'merge fails on a pending check'
        Checks = @($review, $ciPassed, (New-CheckRun 'Test (ubuntu-latest)' $null 'IN_PROGRESS'))
        ForAutoMerge = $false
        Problems = @('Test (ubuntu-latest): status=IN_PROGRESS')
    },
    @{
        Name = 'merge ignores a status context with the required name'
        Checks = @($review, (New-StatusContext 'CI Passed' 'SUCCESS'))
        ForAutoMerge = $false
        Problems = @('CI Passed: required check has not succeeded')
    },
    @{
        Name = 'merge fails on an empty rollup'
        Checks = @()
        ForAutoMerge = $false
        Problems = @('no checks registered on this head')
    },
    # Arm auto-merge: GitHub waits for CI, but nothing may have failed and the review must exist.
    @{
        Name = 'arm passes right after ready, before CI registers'
        Checks = @($review, $draftAggregator, (New-CheckRun 'Pack' 'SKIPPED'))
        ForAutoMerge = $true
        Problems = @()
    },
    @{
        Name = 'arm passes while CI is running'
        Checks = @($review, (New-CheckRun 'Test (ubuntu-latest)' $null 'IN_PROGRESS'), (New-CheckRun 'CI Passed' $null 'QUEUED'), (New-StatusContext 'external' 'PENDING'))
        ForAutoMerge = $true
        Problems = @()
    },
    @{
        Name = 'arm fails on a failed check'
        Checks = @($review, (New-CheckRun 'Test (windows-latest)' 'FAILURE'))
        ForAutoMerge = $true
        Problems = @('Test (windows-latest): conclusion=FAILURE')
    },
    @{
        Name = 'arm fails on a cancelled check'
        Checks = @($review, (New-CheckRun 'CI Passed' 'CANCELLED'))
        ForAutoMerge = $true
        Problems = @('CI Passed: conclusion=CANCELLED')
    },
    # Only the newest run of each check counts; older superseded runs are ignored.
    @{
        Name = 'arm passes when a newer review run superseded a cancelled one'
        Checks = @((New-TimedCheckRun 'claude-review' 'CANCELLED' '2026-12-12T12:47:44Z'), (New-TimedCheckRun 'claude-review' 'SUCCESS' '2026-12-12T12:58:16Z'))
        ForAutoMerge = $true
        Problems = @()
    },
    @{
        Name = 'merge passes when a newer CI run superseded a cancelled one'
        Checks = @($review, (New-TimedCheckRun 'CI Passed' 'CANCELLED' '2026-12-12T12:00:00Z' -Workflow 'CI/CD'), (New-TimedCheckRun 'CI Passed' 'SUCCESS' '2026-12-12T13:00:00Z' -Workflow 'CI/CD'))
        ForAutoMerge = $false
        Problems = @()
    },
    @{
        Name = 'arm fails when the newest review run was cancelled after an older success'
        Checks = @((New-TimedCheckRun 'claude-review' 'SUCCESS' '2026-12-12T12:47:44Z'), (New-TimedCheckRun 'claude-review' 'CANCELLED' '2026-12-12T12:58:16Z'))
        ForAutoMerge = $true
        Problems = @('claude-review: conclusion=CANCELLED', 'claude-review: review check has not succeeded on this head')
    },
    @{
        Name = 'merge fails when the newest CI run failed after an older success'
        Checks = @($review, (New-TimedCheckRun 'CI Passed' 'FAILURE' '2026-12-12T13:00:00Z' -Workflow 'CI/CD'), (New-TimedCheckRun 'CI Passed' 'SUCCESS' '2026-12-12T12:00:00Z' -Workflow 'CI/CD'))
        ForAutoMerge = $false
        Problems = @('CI Passed: conclusion=FAILURE', 'CI Passed: required check has not succeeded')
    },
    @{
        Name = 'arm fails while a queued review rerun supersedes an older success'
        Checks = @((New-TimedCheckRun 'claude-review' 'SUCCESS' '2026-12-12T12:47:44Z'), (New-TimedCheckRun 'claude-review' $null '0001-01-01T00:00:00Z' 'QUEUED'))
        ForAutoMerge = $true
        Problems = @('claude-review: status=QUEUED', 'claude-review: review check has not succeeded on this head')
    },
    @{
        Name = 'arm keeps both runs when their order is unknown'
        Checks = @((New-CheckRun 'claude-review' 'CANCELLED'), $review)
        ForAutoMerge = $true
        Problems = @('claude-review: conclusion=CANCELLED')
    },
    @{
        Name = 'arm keeps a later failure beside a completed run without a start time'
        Checks = @((New-TimedCheckRun 'claude-review' 'SUCCESS' $null), (New-TimedCheckRun 'claude-review' 'FAILURE' '2026-12-12T12:58:16Z'))
        ForAutoMerge = $true
        Problems = @('claude-review: conclusion=FAILURE')
    },
    @{
        Name = 'arm keeps a later failure beside a completed run with a year-1 start time'
        Checks = @((New-TimedCheckRun 'build' 'FAILURE' '2026-12-12T12:00:00Z' -Workflow 'CI/CD'), (New-TimedCheckRun 'build' 'SKIPPED' '0001-01-01T00:00:00Z' -Workflow 'CI/CD'), $review)
        ForAutoMerge = $true
        Problems = @('build: conclusion=FAILURE')
    },
    @{
        Name = 'arm passes when a run cancelled before it started finished before the newest run began'
        Checks = @((New-TimedCheckRun 'claude-review' 'CANCELLED' '0001-01-01T00:00:00Z' -CompletedAt '2026-12-12T12:47:44Z'), (New-TimedCheckRun 'claude-review' 'SUCCESS' '2026-12-12T12:58:16Z'))
        ForAutoMerge = $true
        Problems = @()
    },
    @{
        Name = 'arm keeps a run without a start time that finished after the newest run began'
        Checks = @((New-TimedCheckRun 'claude-review' 'CANCELLED' $null -CompletedAt '2026-12-12T12:59:00Z'), (New-TimedCheckRun 'claude-review' 'SUCCESS' '2026-12-12T12:58:16Z'))
        ForAutoMerge = $true
        Problems = @('claude-review: conclusion=CANCELLED')
    },
    @{
        Name = 'arm keeps a later failure beside a run without a start time that finished after it began'
        Checks = @((New-TimedCheckRun 'claude-review' 'SUCCESS' $null -CompletedAt '2026-12-12T12:59:00Z'), (New-TimedCheckRun 'claude-review' 'FAILURE' '2026-12-12T12:58:16Z'))
        ForAutoMerge = $true
        Problems = @('claude-review: conclusion=FAILURE')
    },
    @{
        Name = 'merge keeps both unstarted runs of one check'
        Checks = @((New-TimedCheckRun 'build' $null $null 'QUEUED' -Workflow 'CI/CD'), (New-TimedCheckRun 'build' $null '0001-01-01T00:00:00Z' 'WAITING' -Workflow 'CI/CD'), (New-TimedCheckRun 'build' 'SUCCESS' '2026-12-12T12:00:00Z' -Workflow 'CI/CD'))
        ForAutoMerge = $false
        Problems = @('build: status=QUEUED', 'build: status=WAITING', 'CI Passed: required check has not succeeded')
    },
    @{
        Name = 'arm judges same-named checks from different workflows separately'
        Checks = @($review, (New-TimedCheckRun 'build' 'FAILURE' '2026-12-12T12:00:00Z' -Workflow 'Docs'), (New-TimedCheckRun 'build' 'SUCCESS' '2026-12-12T13:00:00Z' -Workflow 'CI/CD'))
        ForAutoMerge = $true
        Problems = @('build: conclusion=FAILURE')
    },
    @{
        Name = 'arm orders runs parsed into DateTime by ConvertFrom-Json'
        Checks = @('[{"name":"claude-review","status":"COMPLETED","conclusion":"CANCELLED","startedAt":"2026-12-12T12:47:44Z","workflowName":"Claude Code Review"},{"name":"claude-review","status":"COMPLETED","conclusion":"SUCCESS","startedAt":"2026-12-12T12:58:16Z","workflowName":"Claude Code Review"}]' | ConvertFrom-Json)
        ForAutoMerge = $true
        Problems = @()
    },
    @{
        Name = 'arm fails while the review is running'
        Checks = @((New-CheckRun 'claude-review' $null 'IN_PROGRESS'))
        ForAutoMerge = $true
        Problems = @('claude-review: status=IN_PROGRESS', 'claude-review: review check has not succeeded on this head')
    },
    @{
        Name = 'arm fails when the review was skipped'
        Checks = @((New-CheckRun 'claude-review' 'SKIPPED'))
        ForAutoMerge = $true
        Problems = @('claude-review: review check has not succeeded on this head')
    },
    @{
        Name = 'arm fails without a review check'
        Checks = @($ciPassed)
        ForAutoMerge = $true
        Problems = @('claude-review: review check has not succeeded on this head')
    },
    @{
        Name = 'arm fails on an unknown status'
        Checks = @($review, (New-CheckRun 'odd' $null 'MYSTERY'))
        ForAutoMerge = $true
        Problems = @('odd: status=MYSTERY')
    }
)

foreach ($case in $cases) {
    $problems = @(Get-CheckProblem -Checks $case.Checks -RequiredChecks @('CI Passed') -ReviewCheck 'claude-review' -ForAutoMerge:$case.ForAutoMerge)
    if (($problems -join ' | ') -ne ($case.Problems -join ' | ')) {
        throw "Case '$($case.Name)' expected [$($case.Problems -join ' | ')], got [$($problems -join ' | ')]"
    }
}

Write-Host "OK check gate tests passed ($($cases.Count) cases)."
