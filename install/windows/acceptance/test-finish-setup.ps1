# Inert function-AST orchestration fixtures. No Hyper-V, auth, elevation or desktop calls.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
$tokens = $null; $errors = $null
$source = Join-Path $PSScriptRoot 'finish-setup.ps1'
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
Assert ($errors.Count -eq 0) 'Finish script parse failed.'
foreach ($definition in $ast.FindAll({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -cne 'Get-FixedVM' }, $true)) {
    Invoke-Expression $definition.Extent.Text
}
$realFinishCheckpoint = ${function:Invoke-FinishCheckpoint}
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-finish-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $fixture 'install/windows/acceptance'
$artifacts = Join-Path $fixture '.artifacts/windows-acceptance'
$vmId = [guid]'3d705911-139f-44e1-909c-94f9786ec130'
$run = '11111111-1111-4111-8111-111111111111'
$previous = [guid]'a2c95d81-ba39-408a-a350-0850c193515a'
$phase = 'automation-ready-product-absent'
$null = New-Item -ItemType Directory -Path $root -Force
$null = New-Item -ItemType Directory -Path (Join-Path $artifacts "runs/$run") -Force
$null = New-Item -ItemType Directory -Path (Join-Path $artifacts "baselines/$vmId") -Force
$baselinePath = Join-Path $artifacts "baselines/$vmId/$phase-22222222-2222-4222-8222-222222222222.json"
function Write-Fixture($Path, $Value) { [IO.File]::WriteAllText($Path, ($Value | ConvertTo-Json -Depth 12)) }
function Assert-FinishHost { if ($global:finishFixture_case -ceq 'host') { throw 'Synthetic host rejection.' } }
function Get-VM {
    $identity = $vmId
    if ($global:finishFixture_case -ceq 'vm-mismatch') { $identity = [guid]::Empty }
    $state = 'Running'
    if ($global:finishFixture_stops -gt 0 -and $global:finishFixture_case -cne 'timeout') { $state = 'Off' }
    if ($global:finishFixture_case -ceq 'delayed-off' -and $global:finishFixture_stops -gt 0 -and $global:finishFixture_sleeps -lt 2) { $state = 'Stopping' }
    [pscustomobject]@{ Id = $identity; Name = 'Skillhold-PR24-W11'; State = $state }
}
function Get-VMSnapshot {
    param($VM, $Name, $ErrorAction)
    if ($Name) { return }
    [pscustomobject]@{ Name = 'clean-windows'; Id = [guid]'804c28a6-572d-4c96-8867-2870a9fa5c22'; VMId = $vmId }
    if ($global:finishFixture_case -ceq 'existing' -or $global:finishFixture_checkpoints -gt 0) {
        $owner = $vmId
        if ($global:finishFixture_case -ceq 'snapshot-mismatch') { $owner = [guid]::Empty }
        if ($global:finishFixture_case -cne 'snapshot-missing') {
            [pscustomobject]@{ Name = $phase; Id = [guid]'33333333-3333-4333-8333-333333333333'; VMId = $owner }
        }
    }
}
function Invoke-FinishUpgrade {
    param($Root, $PreviousId, $Manifest)
    $global:finishFixture_upgrades++
    $global:finishFixture_upgrade | ConvertTo-Json -Depth 10
}
function Assert-FinishNative {
    param($Root, $Result, $RunId)
    # Call the real private validator, without transport or desktop operations.
    $module = Import-Module (Join-Path $PSScriptRoot 'host.psm1') -Force -PassThru
    & $module { param($r,$id) Assert-GuestResult $r $id } $Result $RunId
}
function Stop-VM {
    param($VM, [switch]$AsJob, $Confirm)
    Assert ($VM.Id -eq $vmId -and $AsJob -and $Confirm -eq $false) 'Shutdown arguments differ.'
    $global:finishFixture_stops++
    if ($global:finishFixture_case -ceq 'shutdown-error') { throw 'Synthetic shutdown error.' }
}
function Start-Sleep { param($Milliseconds) Assert ($Milliseconds -ge 0 -and $Milliseconds -le 250) 'Unbounded sleep.'; $global:finishFixture_sleeps++ }
function Get-FinishElapsed { param($Watch) if ($global:finishFixture_case -ceq 'timeout') { 60 } else { 0 } }
function Invoke-FinishCheckpoint {
    param($Root, $Baseline, $Report)
    if ($global:finishFixture_case -ceq 'real-checkpoint-report') {
        & $realFinishCheckpoint $Root $Baseline $Report
        return
    }
    Assert ($global:finishFixture_stops -eq 1 -and (Get-VM).State -ceq 'Off' -and $Baseline -ceq $baselinePath) 'Unsafe checkpoint invocation.'
    $global:finishFixture_checkpoints++
    $value = @{ schemaVersion = 1; status = 'PASS'; vmName = 'Skillhold-PR24-W11'; vmGuid = $vmId.ToString('D'); checkpoint = $phase }
    if ($global:finishFixture_case -ceq 'checkpoint-fail') { $value.status = 'UNVERIFIED' }
    Write-Fixture $Report $value
    if ($global:finishFixture_case -ceq 'checkpoint-output') { 'invalid-json'; return }
    if ($global:finishFixture_case -ceq 'checkpoint-artifact') { [IO.File]::WriteAllText($Report, 'invalid-json') }
    $value | ConvertTo-Json
}
# Use the actual vm.ps1 report writer and checkpoint branch in a synthetic script.
# Omit its host preflight entirely; every Hyper-V command resolves to an inert stub.
$vmAst = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'vm.ps1'), [ref]$tokens, [ref]$errors)
Assert ($errors.Count -eq 0) 'VM script parse failed.'
$writer = $vmAst.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq 'Save-Report' }, $true)
$vmSwitch = $vmAst.Find({ param($n) $n -is [Management.Automation.Language.SwitchStatementAst] }, $true)
$branch = @($vmSwitch.Clauses | Where-Object { $_.Item1.Value -ceq 'Checkpoint' })[0].Item2
$inertVm = 'param($Action,$VMName,$CheckpointName,$BaselineReportPath,$ReportPath)' + "`r`n" +
    $writer.Extent.Text + "`r`n" + '$vm = Get-VM' + "`r`n" + $branch.Extent.Text.Substring(1, $branch.Extent.Text.Length - 2)
[IO.File]::WriteAllText((Join-Path $root 'vm.ps1'), $inertVm)
function Checkpoint-VM { param($VM, $SnapshotName) $global:finishFixture_checkpoints++ }
try {
    $cases = @('pass','real-checkpoint-report','delayed-off','host','vm-mismatch','existing','native-fail','native-unverified','smoke-fail','run-mismatch','request-bind','observed-mismatch','baseline-fail','baseline-string','baseline-bind','baseline-path','baseline-size','timeout','shutdown-error','checkpoint-fail','checkpoint-output','checkpoint-artifact','snapshot-mismatch','snapshot-missing')
    foreach ($global:finishFixture_case in $cases) {
        $global:finishFixture_stops = 0; $global:finishFixture_upgrades = 0; $global:finishFixture_checkpoints = 0; $global:finishFixture_sleeps = 0
        $native = @{ schemaVersion = 1; runId = $run; scenario = 'native-smoke'; status = 'PASS'; reason = 'Synthetic fixture.'; startedUtc = '2026-10-24T00:00:00Z'; completedUtc = '2026-10-24T00:00:01Z'; evidence = @(); checks = @(
            @{ name = 'unlocked-interactive-desktop'; passed = $true; observed = @{ sessionId = 2; childApartmentState = 'MTA' } },
            @{ name = 'native-window-pid-handle'; passed = $true; observed = @{ processId = 42; nativeWindowHandle = 100 } },
            @{ name = 'uia-synthetic-label-text'; passed = $true; observed = @{ name = "Skillhold synthetic $run"; controlType = 'ControlType.Pane'; controlClass = 'Static'; ownerVerified = $true; nativeControlHandle = 101 } }
        ) }
        $envelope = @{ schemaVersion = 1; vmGuid = $vmId.ToString('D'); baseline = @{ schemaVersion = 1; phase = $phase; status = 'PASS'; baselineReady = $true } }
        $global:finishFixture_upgrade = @{ schemaVersion = 1; status = 'PASS'; archive = 'bundles\archive-44444444-4444-4444-8444-444444444444'; reportPath = (Join-Path $artifacts 'upgrade-runner-44444444-4444-4444-8444-444444444444.json'); smoke = @{ status = 'PASS'; runId = $run }; baseline = @{ status = 'PASS'; phase = $phase; baselineReady = $true; evidencePath = $baselinePath } }
        switch ($global:finishFixture_case) {
            'native-fail' { $global:finishFixture_upgrade.status = 'FAIL' }
            'native-unverified' { $global:finishFixture_upgrade.status = 'UNVERIFIED' }
            'smoke-fail' { $global:finishFixture_upgrade.smoke.status = 'FAIL' }
            'run-mismatch' { $native.runId = $previous.ToString('D') }
            'observed-mismatch' { $native.checks[2].observed.controlClass = 'Wrong' }
            'baseline-fail' { $global:finishFixture_upgrade.baseline.status = 'UNVERIFIED' }
            'baseline-string' { $global:finishFixture_upgrade.baseline.baselineReady = 'true' }
            'baseline-bind' { $envelope.vmGuid = [guid]::Empty.ToString('D') }
            'baseline-path' { $global:finishFixture_upgrade.baseline.evidencePath = Join-Path $fixture 'unbound.json' }
        }
        Write-Fixture (Join-Path $artifacts "runs/$run/result.json") $native
        $request = @{ schemaVersion = 1; vmGuid = $vmId.ToString('D'); requestJson = (@{ schemaVersion = 1; runId = $run; scenario = 'native-smoke' } | ConvertTo-Json -Compress) }
        if ($global:finishFixture_case -ceq 'request-bind') { $request.vmGuid = [guid]::Empty.ToString('D') }
        Write-Fixture (Join-Path $artifacts "runs/$run/request.json") $request
        Write-Fixture $baselinePath $envelope
        if ($global:finishFixture_case -ceq 'baseline-size') { [IO.File]::WriteAllText($baselinePath, (' ' * 32769)) }
        $result = Invoke-FinishSetup $root $previous 'synthetic-manifest.json'
        if ($global:finishFixture_case -cin @('pass','delayed-off','real-checkpoint-report')) {
            Assert ($result.status -ceq 'PASS' -and $global:finishFixture_stops -eq 1 -and $global:finishFixture_checkpoints -eq 1 -and $result.vmState -ceq 'Off' -and $result.checkpointId) 'Valid setup failed.'
        } else {
            if ($global:finishFixture_case -cin @('checkpoint-output','checkpoint-artifact')) { Assert ($result.verificationStep -ceq $global:finishFixture_case) 'Checkpoint diagnostic lost its failure boundary.' }
            Assert ($result.status -cne 'PASS') "Invalid setup passed: $global:finishFixture_case"
            if ($global:finishFixture_case -cin @('existing','timeout')) { Assert ($result.status -ceq 'NEEDS_HUMAN') 'Missing human gate.' }
            if ($global:finishFixture_case -cnotin @('timeout','shutdown-error','checkpoint-fail','checkpoint-output','checkpoint-artifact','snapshot-mismatch','snapshot-missing')) { Assert ($global:finishFixture_stops -eq 0 -and $global:finishFixture_checkpoints -eq 0) "Failure mutated VM: $global:finishFixture_case" }
            if ($global:finishFixture_case -cin @('host','vm-mismatch','existing')) { Assert ($global:finishFixture_upgrades -eq 0) 'Preflight ran upgrade.' }
            if ($global:finishFixture_case -cin @('timeout','shutdown-error')) { Assert ($global:finishFixture_stops -eq 1 -and $global:finishFixture_checkpoints -eq 0) 'Shutdown repeated or checkpointed.' }
        }
    }
    # Real artifact reader rejects a directory and mismatched binding too.
    foreach ($arguments in @(@($baselinePath, (Join-Path $fixture 'other.json')), @($root, $root))) {
        $rejected = $false
        try { $null = Read-FinishArtifact $arguments[0] $arguments[1] } catch { $rejected = $true }
        Assert $rejected 'Unsafe artifact accepted.'
    }
    "PASS: $($cases.Count) inert finish-setup orchestration cases and artifact guards."
} finally {
    Remove-Variable -Name 'finishFixture_*' -Scope Global -ErrorAction SilentlyContinue
    $resolved = [IO.Path]::GetFullPath($fixture)
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
    if ($resolved.StartsWith($temp, [StringComparison]::OrdinalIgnoreCase) -and [IO.Path]::GetFileName($resolved) -like 'skillhold-finish-*') { Remove-Item -LiteralPath $resolved -Recurse -Force }
}
