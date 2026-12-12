#!/usr/bin/env pwsh
# Check classification for Assert-PrGreen.ps1. Returns one problem string per reason the
# rollup does not allow the requested action; an empty result allows it.
#
# Merge now (default): every check is terminal and passing (CheckRun: COMPLETED with
# SUCCESS/SKIPPED/NEUTRAL; StatusContext: SUCCESS), and every -RequiredChecks name has a
# check run that SUCCEEDED. Skipped is not enough there: draft PR events skip CI, so right
# after a PR is marked ready its rollup can hold only skipped CI checks.
#
# Arm auto-merge (-ForAutoMerge): GitHub waits for the ruleset's required checks itself, so
# queued or running checks are allowed. Nothing may have failed, and the -ReviewCheck run
# must have succeeded on this head so its findings exist before arming. Unknown states fail
# closed rather than being mistaken for pending work.
#
# Only the newest run of each check (same workflowName and name) is classified, as GitHub's
# ruleset does: a cancelled run that a later run of the same check superseded no longer
# denies. Order is by startedAt; a run that is not completed and has not started yet was
# created after every run that has, so it counts as newest. A completed run without a start
# time (for example one cancelled while queued) is dropped only when its completedAt is before
# the newest run's start, so it finished before that run began; otherwise its order is unknown
# and every run of its check is kept. When the newest runs tie, all of them are kept too, so an
# ambiguous order fails closed. Two distinct jobs that share a name inside one workflow are
# treated as runs of one check, as the ruleset does. Status contexts are already one entry per
# context.
function ConvertTo-CheckRunTime {
    [CmdletBinding()]
    param([AllowNull()][object]$Value)

    if ($null -eq $Value) {
        return $null
    }

    # ConvertFrom-Json turns ISO 8601 strings into DateTime; queued runs report year 1.
    $text = if ($Value -is [datetime]) { $Value.ToUniversalTime().ToString('o') } else { [string]$Value }
    $parsed = [datetimeoffset]::MinValue
    $styles = [System.Globalization.DateTimeStyles]::AssumeUniversal
    if ([datetimeoffset]::TryParse($text, [cultureinfo]::InvariantCulture, $styles, [ref]$parsed) -and $parsed.Year -gt 1) {
        return $parsed
    }

    return $null
}

function Select-NewestCheckRun {
    [CmdletBinding()]
    param([AllowNull()][object[]]$Checks)

    $unstarted = [datetimeoffset]::MaxValue
    $runs = [System.Collections.Generic.List[object]]::new()
    $newestByKey = @{}
    foreach ($c in @($Checks)) {
        if (-not ($c.PSObject.Properties['status'] -and $null -ne $c.status -and $c.PSObject.Properties['name'])) {
            # Status contexts and unrecognized entries pass through unchanged.
            $runs.Add([pscustomobject]@{ Key = $null; Started = $null; Completed = $null; Check = $c })
            continue
        }

        $started = if ($c.PSObject.Properties['startedAt']) { ConvertTo-CheckRunTime $c.startedAt } else { $null }
        $completed = $null
        if ($null -eq $started) {
            if ($c.status -eq 'COMPLETED') {
                # A finished run without a start time is not known to be newest.
                $completed = if ($c.PSObject.Properties['completedAt']) { ConvertTo-CheckRunTime $c.completedAt } else { $null }
            }
            else {
                $started = $unstarted
            }
        }

        $workflow = if ($c.PSObject.Properties['workflowName']) { [string]$c.workflowName } else { '' }
        $key = "$workflow`n$($c.name)"
        $runs.Add([pscustomobject]@{ Key = $key; Started = $started; Completed = $completed; Check = $c })
        if ($null -ne $started -and (-not $newestByKey.ContainsKey($key) -or $started -gt $newestByKey[$key])) {
            $newestByKey[$key] = $started
        }
    }

    # A completed run without a start time that did not finish before the newest start leaves
    # its check's order unknown.
    $unorderedKeys = [System.Collections.Generic.HashSet[string]]::new()
    foreach ($run in $runs) {
        if ($null -ne $run.Key -and $null -eq $run.Started -and
            -not ($null -ne $run.Completed -and $newestByKey.ContainsKey($run.Key) -and $run.Completed -lt $newestByKey[$run.Key])) {
            [void]$unorderedKeys.Add($run.Key)
        }
    }

    # Keep the input order so problem messages stay stable.
    foreach ($run in $runs) {
        if ($null -eq $run.Key -or $unorderedKeys.Contains($run.Key) -or ($null -ne $run.Started -and $run.Started -eq $newestByKey[$run.Key])) {
            $run.Check
        }
    }
}

function Get-CheckProblem {
    [CmdletBinding()]
    param(
        [AllowNull()]$Checks,
        [Parameter(Mandatory)][string[]]$RequiredChecks,
        [Parameter(Mandatory)][string]$ReviewCheck,
        [switch]$ForAutoMerge
    )

    $checkList = @($Checks | Where-Object { $null -ne $_ })
    if ($checkList.Count -eq 0) {
        return 'no checks registered on this head'
    }

    $checkList = @(Select-NewestCheckRun -Checks $checkList)

    $passingConclusions = @('SUCCESS', 'SKIPPED', 'NEUTRAL')
    $pendingStatuses = @('QUEUED', 'IN_PROGRESS', 'WAITING', 'REQUESTED', 'PENDING')
    $pendingStates = @('PENDING', 'EXPECTED')

    foreach ($c in $checkList) {
        if ($c.PSObject.Properties['status'] -and $null -ne $c.status) {
            if ($c.status -eq 'COMPLETED') {
                if ($passingConclusions -notcontains $c.conclusion) { "$($c.name): conclusion=$($c.conclusion)" }
            }
            elseif (-not ($ForAutoMerge -and $c.name -ne $ReviewCheck -and $pendingStatuses -contains $c.status)) {
                "$($c.name): status=$($c.status)"
            }
        }
        elseif ($c.PSObject.Properties['state'] -and $null -ne $c.state) {
            if ($c.state -ne 'SUCCESS' -and -not ($ForAutoMerge -and $pendingStates -contains $c.state)) {
                "$($c.context): state=$($c.state)"
            }
        }
        else {
            "unrecognized check entry: $($c | ConvertTo-Json -Compress)"
        }
    }

    $mustSucceed = if ($ForAutoMerge) { @($ReviewCheck) } else { $RequiredChecks }
    foreach ($name in $mustSucceed) {
        $succeeded = @($checkList | Where-Object {
                $_.PSObject.Properties['name'] -and $_.name -eq $name -and
                $_.status -eq 'COMPLETED' -and $_.conclusion -eq 'SUCCESS'
            })
        if ($succeeded.Count -eq 0) {
            if ($ForAutoMerge) { "${name}: review check has not succeeded on this head" }
            else { "${name}: required check has not succeeded" }
        }
    }
}
