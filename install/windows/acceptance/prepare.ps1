# Human-operated setup only. Run in an elevated Windows PowerShell 5.1 process.
[CmdletBinding()]
param([switch]$StartForFinalSignIn)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

function Assert-PrepareVM($VM) {
    if ($null -eq $VM -or $VM.Name -cne 'Skillhold-PR24-W11' -or
        [guid]$VM.Id -ne [guid]'3d705911-139f-44e1-909c-94f9786ec130') {
        throw 'Dedicated VM identity mismatch.'
    }
}
function Assert-PrepareCredential($Credential) {
    # SecureString.Length does not materialize the password.
    if ($null -eq $Credential -or $Credential.Password.Length -eq 0) {
        throw 'A nonempty guest password is required.'
    }
}
function Get-PrepareDecision($Snapshots) {
    $names = @($Snapshots | ForEach-Object { $_.Name })
    if ($names -contains 'automation-ready-product-absent') { return 'preserve-ready-stop' }
    if ($names -contains 'clean-windows') { return 'preserve-clean-continue' }
    return 'capture-clean'
}
function Save-PrepareStatus([string]$Status, [string]$Stage, [string]$Code, [string]$FailureType = 'none') {
    $path = Join-Path $evidenceRoot ('prepare-' + [guid]::NewGuid().ToString('D') + '.json')
    $record = [ordered]@{
        schemaVersion = 1; status = $Status; stage = $Stage; code = $Code; failureType = $FailureType
        collectedUtc = [DateTime]::UtcNow.ToString('o'); vmGuid = $vmId.ToString('D')
        decision = $decision; observations = $observations.ToArray(); reportPath = $path
    }
    $json = $record | ConvertTo-Json -Depth 6
    [IO.File]::WriteAllText($path, $json)
    Write-Output $json
}
function Stop-PrepareGuest {
    $vm = Get-VM -Id $vmId
    Assert-PrepareVM $vm
    if ($vm.State.ToString() -eq 'Off') { return }
    # Hyper-V requests guest integration-service shutdown. Never Force or TurnOff.
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $job = Stop-VM -VM $vm -AsJob -Confirm:$false
    if ($null -eq (Wait-Job -Job $job -Timeout 40) -or $job.State -ne 'Completed') {
        # Do not Stop-Job/Remove-Job: a stuck operation must not block this verdict.
        throw 'Graceful guest shutdown needs operator review.'
    }
    $null = Receive-Job -Job $job -ErrorAction Stop
    while ($clock.Elapsed.TotalSeconds -lt 40) {
        $vm = Get-VM -Id $vmId
        Assert-PrepareVM $vm
        if ($vm.State.ToString() -eq 'Off') { return }
        Start-Sleep -Milliseconds 200
    }
    throw 'Guest did not reach Off before the deadline.'
}
function Save-PrepareCheckpoint([string]$Name, $Baseline) {
    if ($Baseline.status -cne 'PASS' -or -not $Baseline.baselineReady -or $Baseline.phase -cne $Name) {
        throw 'Baseline did not pass.'
    }
    Stop-PrepareGuest
    $vm = Get-VM -Id $vmId
    Assert-PrepareVM $vm
    if (@(Get-VMSnapshot -VM $vm | Where-Object Name -eq $Name).Count) {
        throw 'Checkpoint appeared during preparation. Preserve it and review.'
    }
    # vm.ps1 independently enforces Off, immutable name and VM-bound baseline.
    & (Join-Path $PSScriptRoot 'vm.ps1') -Action Checkpoint -VMName 'Skillhold-PR24-W11' -CheckpointName $Name -BaselineReportPath $Baseline.evidencePath -ReportPath (Join-Path $evidenceRoot ('checkpoint-' + [guid]::NewGuid().ToString('D') + '.json'))
}
function Start-PrepareGuest {
    $vm = Get-VM -Id $vmId
    Assert-PrepareVM $vm
    if ($vm.State.ToString() -eq 'Off') { $null = Start-VM -VM $vm }
    elseif ($vm.State.ToString() -ne 'Running') { throw 'VM state needs operator review.' }
}

$vmId = [guid]'3d705911-139f-44e1-909c-94f9786ec130'
$evidenceRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance'))
$null = New-Item -ItemType Directory -Path $evidenceRoot -Force
$observations = New-Object 'Collections.Generic.List[object]'
$decision = 'not-inspected'
$stage = 'host-prerequisites'
$credential = $null
$session = $null
try {
    if ($PSVersionTable.PSEdition -cne 'Desktop' -or $PSVersionTable.PSVersion -lt [version]'5.1') { throw 'Use Windows PowerShell 5.1.' }
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Operator elevation is required.' }
    Import-Module Hyper-V
    $module = Import-Module (Join-Path $PSScriptRoot 'host.psm1') -Force -PassThru
    $stage = 'vm-inventory'
    $vm = Get-VM -Id $vmId
    Assert-PrepareVM $vm
    $snapshots = @(Get-VMSnapshot -VM $vm)
    $decision = Get-PrepareDecision $snapshots
    $observations.Add(@{ state = $vm.State.ToString(); checkpoints = @($snapshots | ForEach-Object { @{ name = $(if ($_.Name -cin @('clean-windows', 'automation-ready-product-absent', 'enrolled-version-a')) { $_.Name } else { 'other' }); id = $_.Id.ToString('D') } }) })
    $firmware = Get-VMFirmware -VM $vm
    $security = Get-VMSecurity -VM $vm
    $observations.Add(@{ kind = 'vm-configuration'; generation = $vm.Generation; processors = $vm.ProcessorCount; startupMemoryBytes = $vm.MemoryStartup; secureBoot = $firmware.SecureBoot.ToString(); tpmEnabled = $security.TpmEnabled })
    Save-PrepareStatus 'NEEDS_HUMAN' $stage 'inventory-recorded'
    if ($decision -eq 'preserve-ready-stop') {
        Write-Host 'Ready checkpoint already exists and is preserved. Review existing evidence; use operator.ps1 -Phase Smoke explicitly if another smoke is wanted. This helper will not restore or repeat setup.'
        return
    }
    $stage = 'credential-entry'
    $knownSessions = @(Get-PSSession | Where-Object {
        $_.Runspace.ConnectionInfo.GetType().FullName -eq 'System.Management.Automation.Runspaces.VMConnectionInfo' -and
        $_.Runspace.ConnectionInfo.VMGuid -eq $vmId
    })
    $existingSessions = @($knownSessions | Where-Object { $_.State.ToString() -eq 'Opened' -and $_.Availability.ToString() -eq 'Available' })
    if ($existingSessions.Count -eq 1) {
        $session = $existingSessions[0]
        $credential = $session.Runspace.ConnectionInfo.Credential
        Write-Host 'Reusing the authenticated dedicated-VM session in this operator process.'
    } elseif ($existingSessions.Count -gt 1) { throw 'More than one dedicated-VM session exists. Review them locally before retrying.' }
    elseif ($knownSessions.Count -eq 1) { $credential = $knownSessions[0].Runspace.ConnectionInfo.Credential }
    if ($null -eq $credential) { $credential = Get-Credential -Message 'Dedicated guest account. Enter its nonempty password once; it stays in this process for preparation.' }
    Assert-PrepareCredential $credential
    $stage = 'start-guest'
    Start-PrepareGuest
    # Interactive authentication is an operator gate, separate from bounded scenarios.
    $stage = 'operator-authentication'
    if ($null -eq $session) { $session = New-PSSession -VMId $vmId -Credential $credential }
    $stage = 'stage-guest'
    $sid = & $module { param($s) Invoke-GuestExchange $s { [Security.Principal.WindowsIdentity]::GetCurrent().User.Value } @() 10 } $session
    $staged = Initialize-SkillholdGuest -Session $session -GuestUserSid $sid
    $observations.Add(@{ stage = $stage; staging = $staged })
    if ($staged.status -cne 'NEEDS_HUMAN') { throw 'Guest staging did not succeed.' }
    if ($decision -eq 'capture-clean') {
        $stage = 'clean-baseline'
        $clean = Get-SkillholdBaseline -Session $session -Phase clean-windows -EvidenceRoot $evidenceRoot
        $observations.Add(@{ stage = $stage; baseline = $clean })
        if ($clean.status -cne 'PASS' -or -not $clean.baselineReady) { throw 'Clean baseline did not pass.' }
        Save-PrepareStatus 'NEEDS_HUMAN' $stage 'evidence-exported'
        $stage = 'clean-checkpoint'
        Save-PrepareCheckpoint 'clean-windows' $clean
        $session = $null
    }
    $stage = 'start-for-bootstrap'
    Start-PrepareGuest
    Write-Host 'Inside the dedicated guest, sign in manually as the same account. Run this command yourself to register the interactive worker:'
    Write-Host 'powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File C:\SkillholdAcceptance\guest\bootstrap.ps1 -DedicatedGuest'
    Write-Host 'Keep that guest desktop signed in and unlocked. No product install or acceptance suite is run.'
    $stage = 'human-bootstrap'
    Save-PrepareStatus 'NEEDS_HUMAN' $stage 'awaiting-manual-signin-and-bootstrap'
    # Explicit human gate, outside the scenario deadline. No desktop inspection.
    if ((Read-Host 'Type READY once signed in and bootstrap is done') -cne 'READY') { return }
    # Reconnect exactly once with the retained process-local credential, no retry loop.
    $stage = 'operator-reauthentication'
    $session = New-PSSession -VMId $vmId -Credential $credential
    $stage = 'native-smoke'
    $smoke = Invoke-SkillholdScenario -Session $session -EvidenceRoot (Join-Path $evidenceRoot 'runs') -PollSeconds 30
    $observations.Add(@{ stage = $stage; status = $smoke.status; runId = $smoke.runId; evidenceDirectory = $smoke.evidenceDirectory })
    Save-PrepareStatus $smoke.status $stage 'smoke-evidence-exported'
    if ($smoke.status -cne 'PASS') { return }
    $stage = 'ready-baseline'
    $ready = Get-SkillholdBaseline -Session $session -Phase automation-ready-product-absent -EvidenceRoot $evidenceRoot
    if ($ready.status -cne 'PASS' -or -not $ready.baselineReady) { throw 'Ready baseline did not pass.' }
    $observations.Add(@{ stage = $stage; status = 'PASS'; evidencePath = $ready.evidencePath })
    Save-PrepareStatus 'NEEDS_HUMAN' $stage 'evidence-exported'
    $stage = 'ready-checkpoint'
    Save-PrepareCheckpoint 'automation-ready-product-absent' $ready
    if ($StartForFinalSignIn) {
        $stage = 'final-start'
        Start-PrepareGuest
        Write-Host 'Guest started. Final sign-in is manual.'
    }
    Save-PrepareStatus 'PASS' 'complete' 'environment-prepared-product-unverified'
} catch {
    # Fixed vocabulary only. Never include raw errors, credentials or account names.
    $failureType = 'operation'
    if ($_.Exception -is [TimeoutException]) { $failureType = 'timeout' }
    elseif ($_.Exception -is [Management.Automation.Remoting.PSRemotingTransportException]) { $failureType = 'transport' }
    Save-PrepareStatus 'NEEDS_HUMAN' $stage 'operation-stopped-review-required' $failureType
    Write-Host 'Preparation stopped. Review this stage locally; existing state and checkpoints are preserved. No automatic retry or reset was made.'
} finally {
    # No blocking transport teardown. Exit this dedicated operator process when done.
    $session = $null
    $credential = $null
    Write-Host 'Close this dedicated operator PowerShell process when finished to release retained session authentication.'
}
