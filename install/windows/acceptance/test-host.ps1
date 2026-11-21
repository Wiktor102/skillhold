# Safe fixture tests. No VM session, authentication, UI or scheduled task is created.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$modulePath = Join-Path $PSScriptRoot 'host.psm1'
foreach ($file in @($modulePath, $PSCommandPath)) {
    $tokens = $null; $errors = $null
    $null = [Management.Automation.Language.Parser]::ParseFile($file, [ref]$tokens, [ref]$errors)
    if ($errors.Count) { throw 'PowerShell parse failed.' }
}
$module = Import-Module $modulePath -Force -PassThru
$root = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-host-test-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $root
try {
    & $module {
        param($root)
        function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
        function Reject([scriptblock]$Action) {
            $rejected = $false
            try { & $Action } catch { $rejected = $true }
            Assert $rejected 'Expected rejection.'
        }
        Reject { Get-DirectVM ([pscustomobject]@{ Runspace = @{ ConnectionInfo = @{ VMGuid = [guid]::NewGuid() } } }) }
        Reject { Initialize-SkillholdGuest -Session $null -GuestUserSid 'S-1-5-21-1-2-3-1001' }
        # Exercise the real job wrapper against inert command mocks.
        $script:removed = 0
        $script:waitExpires = $true
        $script:jobState = 'Completed'
        function Invoke-Command { param($Session,$ScriptBlock,$ArgumentList,[switch]$AsJob) Assert $AsJob 'Transport must use AsJob.'; return @{ State = $script:jobState } }
        function Wait-Job { param($Job,$Timeout) Assert ($Timeout -ge 1 -and $Timeout -le 10) 'Unbounded wait.'; if (-not $script:waitExpires) { return $Job } }
        function Remove-Job { param($Job,[switch]$Force,$ErrorAction) $script:removed++ }
        function Receive-Job { param($Job,$ErrorAction) return 'inert' }
        Reject { Invoke-GuestExchange $null {} @() 1 }
        Assert ($script:removed -eq 1) 'Timed-out job was not removed.'
        $script:jobState = 'Running'
        Reject { Invoke-GuestExchange $null {} @() 1 }
        Assert ($script:removed -eq 1) 'Running job cleanup could block the deadline.'
        $script:jobState = 'Completed'
        $script:waitExpires = $false
        Assert ((Invoke-GuestExchange $null {} @() 1) -ceq 'inert') 'Completed job not received.'
        $script:vm = '11111111-1111-1111-1111-111111111111'
        function Get-DirectVM($Session) { return $script:vm }
        $script:dispatch = 0
        $script:mode = 'dispatch-timeout'
        $script:packet = $null
        function Invoke-GuestExchange($Session, $Script, $Arguments, $Seconds) {
            Assert ($Seconds -ge 1 -and $Seconds -le 20) 'Invalid exchange deadline.'
            if ($Arguments.Count -eq 2) {
                $script:dispatch++
                Assert (Test-Path -LiteralPath (Join-Path (Join-Path $root $Arguments[0]) 'request.json')) 'Checkpoint must precede dispatch.'
                if ($script:mode -eq 'dispatch-timeout') { throw 'Synthetic transport timeout.' }
                return
            }
            return $script:packet
        }
        $first = Invoke-SkillholdScenario -Session 'fixture' -EvidenceRoot $root -PollSeconds 2
        Assert ($first.status -ceq 'UNVERIFIED') 'Dispatch timeout must be UNVERIFIED.'
        $dir = Join-Path $root $first.runId
        $checkpointPath = Join-Path $dir 'request.json'
        $before = Get-BytesHash ([IO.File]::ReadAllBytes($checkpointPath))
        $script:mode = 'collect'
        $timeout = Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2
        Assert ($timeout.status -ceq 'UNVERIFIED') 'Poll timeout must be UNVERIFIED.'
        Assert (-not (Test-Path -LiteralPath (Join-Path $dir 'result.json'))) 'Host timeout manufactured guest evidence.'
        $result = [pscustomobject]@{
            schemaVersion = 1; runId = $first.runId; scenario = 'native-smoke'; status = 'PASS'; reason = 'Synthetic fixture.'
            startedUtc = '2026-10-24T12:00:00Z'; completedUtc = '2026-10-24T12:00:01Z'
            checks = @(
                [pscustomobject]@{ name = 'unlocked-interactive-desktop'; passed = $true; observed = @{ sessionId = 1; childApartmentState = 'MTA' } },
                [pscustomobject]@{ name = 'native-window-pid-handle'; passed = $true; observed = @{ processId = 42; nativeWindowHandle = 1234 } },
                [pscustomobject]@{ name = 'uia-synthetic-label-text'; passed = $true; observed = @{ name = ('Skillhold synthetic ' + $first.runId); controlType = 'ControlType.Text'; controlClass = 'Static'; ownerVerified = $true; nativeControlHandle = 5678 } })
            evidence = @()
        }
        Assert-GuestResult $result $first.runId
        $result.checks[2].observed.controlType = 'ControlType.Pane'
        Assert-GuestResult $result $first.runId
        $original = $result | ConvertTo-Json -Depth 8 -Compress
        foreach ($change in @(
            { $result.runId = [guid]::NewGuid().ToString('D') },
            { $result.scenario = '../other' },
            { $result.status = 'pass' },
            { $result.schemaVersion = '1' },
            { $result.checks = @() },
            { $result.checks[0].passed = 'true' },
            { $result.checks[0].name = 'uia-synthetic-label-text' },
            { $result.checks[0].observed.sessionId = 0 },
            { $result.checks[1].observed.processId = '42' },
            { $result.checks[2].observed.name = 'wrong synthetic value' },
            { $result.checks[0].observed.childApartmentState = 'STA' },
            { $result.checks[2].observed.controlType = 'ControlType.Window' },
            { $result.checks[2].observed.controlClass = 'Button' },
            { $result.checks[2].observed.ownerVerified = $false },
            { $result.checks[2].observed.ownerVerified = 'true' },
            { $result.checks[2].observed.nativeControlHandle = 0 },
            { $result.checks[2].observed.nativeControlHandle = 1234 },
            { $result.evidence = @('../private.png') },
            { $result.startedUtc = 'invalid' }
        )) {
            $result = $original | ConvertFrom-Json
            & $change
            Reject { Assert-GuestResult $result $first.runId }
        }
        $script:packet = @{ result = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes('{bad')); png = $null }
        $invalid = Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2
        Assert ($invalid.status -ceq 'UNVERIFIED') 'Malformed JSON accepted.'
        Assert (-not (Test-Path -LiteralPath (Join-Path $dir 'result.json'))) 'Malformed result saved as guest final.'
        $script:vm = '22222222-2222-2222-2222-222222222222'
        Reject { Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2 }
        $script:vm = '11111111-1111-1111-1111-111111111111'
        $badPngResult = $original | ConvertFrom-Json
        $badPngResult.status = 'FAIL'
        $badPngResult.evidence = @('synthetic-window.png')
        $badPngJson = $badPngResult | ConvertTo-Json -Depth 8 -Compress
        $script:packet = @{ result = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($badPngJson)); png = [Convert]::ToBase64String([byte[]]@(1,2,3)) }
        $badPng = Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2
        Assert ($badPng.status -ceq 'UNVERIFIED') 'Invalid PNG accepted.'
        Assert (-not (Test-Path -LiteralPath (Join-Path $dir 'synthetic-window.png'))) 'Invalid PNG saved.'
        $script:packet = @{ result = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($original)); png = $null }
        $late = Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2
        Assert ($late.status -ceq 'PASS') 'Late guest final not collected.'
        $again = Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2
        Assert ($again.status -ceq 'PASS') 'Idempotent read failed.'
        Assert ($script:dispatch -eq 1) 'Resume resubmitted request.'
        Assert ($before -ceq (Get-BytesHash ([IO.File]::ReadAllBytes($checkpointPath)))) 'Checkpoint mutated.'
        $finalPath = Join-Path $dir 'result.json'
        $finalHash = Get-BytesHash ([IO.File]::ReadAllBytes($finalPath))
        $changed = $original.Replace('Synthetic fixture.', 'Changed fixture.')
        $script:packet.result = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($changed))
        $conflict = Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2
        Assert ($conflict.status -ceq 'UNVERIFIED') 'Different final evidence accepted.'
        Assert ($finalHash -ceq (Get-BytesHash ([IO.File]::ReadAllBytes($finalPath)))) 'Final evidence overwritten.'
        $checkpoint = [IO.File]::ReadAllText($checkpointPath) | ConvertFrom-Json
        $checkpoint.requestJson = $checkpoint.requestJson.Replace('native-smoke', 'other')
        [IO.File]::WriteAllText($checkpointPath, ($checkpoint | ConvertTo-Json))
        Reject { Resume-SkillholdScenario -Session 'fixture' -RunId $first.runId -EvidenceRoot $root -PollSeconds 2 }
        'PASS: host guards, bounded jobs, malformed results, timeout, resume and immutable evidence fixtures.'
    } $root
} finally {
    Remove-Module $module -Force
    # Only the freshly created private test directory is removed.
    $resolvedRoot = [IO.Path]::GetFullPath($root)
    $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (-not $resolvedRoot.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
        ((Get-Item -LiteralPath $resolvedRoot -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe test cleanup path.' }
    Remove-Item -LiteralPath $resolvedRoot -Recurse -Force
}
