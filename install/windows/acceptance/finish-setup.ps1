# Run in the existing elevated Windows PowerShell 5.1 process with its authenticated Direct session.
[CmdletBinding()]
param(
    [guid]$PreviousRunId = 'a2c95d81-ba39-408a-a350-0850c193515a',
    [string]$BeforeManifestPath = (Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance/bundle-before-control-identity-fix.json')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-FinishHost {
    if ($env:OS -cne 'Windows_NT' -or $PSVersionTable.PSEdition -cne 'Desktop' -or
        $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) { throw 'Host prerequisite.' }
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Host prerequisite.' }
}
function Read-FinishArtifact($Path, $ExpectedPath) {
    $full = [IO.Path]::GetFullPath($Path)
    if ($full -ine [IO.Path]::GetFullPath($ExpectedPath)) { throw 'Evidence binding.' }
    $cursor = $full
    while ($cursor) {
        $item = Get-Item -LiteralPath $cursor -Force
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Evidence path.' }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
    $item = Get-Item -LiteralPath $full -Force
    if ($item.PSIsContainer -or $item.Length -gt 32768) { throw 'Evidence size.' }
    [IO.File]::ReadAllText($full) | ConvertFrom-Json
}
function Invoke-FinishUpgrade($Root, $PreviousId, $Manifest) {
    & (Join-Path $Root 'upgrade-runner.ps1') -PreviousRunId $PreviousId -BeforeManifestPath $Manifest
}
function Assert-FinishNative($Root, $Result, $RunId) {
    $module = Import-Module (Join-Path $Root 'host.psm1') -Force -PassThru
    & $module { param($r, $id) Assert-GuestResult $r $id } $Result $RunId
}
function Invoke-FinishCheckpoint($Root, $BaselineEvidencePath, $CheckpointEvidencePath) {
    & (Join-Path $Root 'vm.ps1') -Action Checkpoint -VMName 'Skillhold-PR24-W11' -CheckpointName 'automation-ready-product-absent' -BaselineReportPath $BaselineEvidencePath -ReportPath $CheckpointEvidencePath
}
function Get-FinishElapsed($Watch) { $Watch.Elapsed.TotalSeconds }
function Invoke-FinishSetup($Root, [guid]$PreviousId, $Manifest) {
    $vmId = [guid]'3d705911-139f-44e1-909c-94f9786ec130'
    $name = 'Skillhold-PR24-W11'
    $phase = 'automation-ready-product-absent'
    $artifacts = [IO.Path]::GetFullPath((Join-Path $Root '../../../.artifacts/windows-acceptance'))
    $record = [ordered]@{ schemaVersion = 1; status = 'UNVERIFIED'; stage = 'host-preflight'; category = 'finish-setup'; reason = 'Setup could not be verified.'; vmGuid = $vmId.ToString('D'); runId = $null; archive = $null; upgradeReportPath = $null; checkpointReportPath = $null; checkpointId = $null; vmState = $null; verificationStep = $null }
    function Get-FixedVM {
        $vms = @(Get-VM | Where-Object { $_.Id -eq $vmId -or $_.Name -ceq $name })
        if ($vms.Count -ne 1 -or $vms[0].Id -ne $vmId -or $vms[0].Name -cne $name) { throw 'VM binding.' }
        $vms[0]
    }
    try {
        Assert-FinishHost
        if ($PreviousId -eq [guid]::Empty) { throw 'Previous identity.' }
        $record.stage = 'vm-preflight'
        $vm = Get-FixedVM
        $existing = @(Get-VMSnapshot -VM $vm | Where-Object Name -ceq $phase)
        if ($existing.Count) {
            $record.status = 'NEEDS_HUMAN'; $record.reason = 'Ready checkpoint already exists; preserve it for human review.'
            return [pscustomobject]$record
        }
        $clean = @(Get-VMSnapshot -VM $vm | Where-Object { $_.Name -ceq 'clean-windows' -and $_.Id -eq [guid]'804c28a6-572d-4c96-8867-2870a9fa5c22' })
        if ($clean.Count -ne 1 -or $vm.State.ToString() -cne 'Running') { throw 'VM prerequisite.' }
        $record.stage = 'upgrade'
        $output = @(Invoke-FinishUpgrade $Root $PreviousId $Manifest)
        if ($output.Count -ne 1 -or $output[0] -isnot [string]) { throw 'Upgrade output.' }
        $upgrade = $output[0] | ConvertFrom-Json
        if ($upgrade.schemaVersion -ne 1) { throw 'Upgrade schema.' }
        if ($upgrade.archive -is [string] -and $upgrade.archive -cmatch '^bundles\\archive-[0-9a-f-]{36}$') { $record.archive = $upgrade.archive }
        $upgradePath = [IO.Path]::GetFullPath($upgrade.reportPath)
        if ([IO.Path]::GetDirectoryName($upgradePath) -ine $artifacts -or
            [IO.Path]::GetFileName($upgradePath) -cnotmatch '^upgrade-runner-[0-9a-f-]{36}\.json$') { throw 'Upgrade report path.' }
        $record.upgradeReportPath = $upgradePath
        if ($upgrade.status -cne 'PASS') {
            if ($upgrade.status -cin @('FAIL','UNVERIFIED','NEEDS_HUMAN')) { $record.status = $upgrade.status }
            $record.reason = 'Upgrade did not pass; evidence preserved and VM left running.'
            return [pscustomobject]$record
        }
        $record.stage = 'smoke-validation'
        $id = [guid]::Empty
        if ($upgrade.smoke.status -cne 'PASS' -or -not [guid]::TryParse([string]$upgrade.smoke.runId, [ref]$id) -or
            $id -eq [guid]::Empty -or $id -eq $PreviousId -or $upgrade.smoke.runId -cne $id.ToString('D')) { throw 'Smoke identity.' }
        $record.runId = $id.ToString('D')
        $requestPath = Join-Path $artifacts ('runs/' + $record.runId + '/request.json')
        $request = Read-FinishArtifact $requestPath $requestPath
        $body = $request.requestJson | ConvertFrom-Json
        if ($request.schemaVersion -ne 1 -or $request.vmGuid -cne $vmId.ToString('D') -or
            $body.schemaVersion -ne 1 -or $body.runId -cne $record.runId -or $body.scenario -cne 'native-smoke') { throw 'Request binding.' }
        $resultPath = Join-Path $artifacts ('runs/' + $record.runId + '/result.json')
        $result = Read-FinishArtifact $resultPath $resultPath
        if ($result.schemaVersion -ne 1 -or $result.runId -cne $record.runId -or $result.scenario -cne 'native-smoke' -or $result.status -cne 'PASS') { throw 'Smoke evidence.' }
        Assert-FinishNative $Root $result $record.runId
        $record.stage = 'baseline-validation'
        $baseline = $upgrade.baseline
        if ($baseline.status -cne 'PASS' -or $baseline.phase -cne $phase -or $baseline.baselineReady -isnot [bool] -or -not $baseline.baselineReady) { throw 'Baseline verdict.' }
        $baselinePath = [IO.Path]::GetFullPath($baseline.evidencePath)
        $baselineDirectory = Join-Path $artifacts ('baselines/' + $vmId.ToString('D'))
        if ([IO.Path]::GetDirectoryName($baselinePath) -ine $baselineDirectory -or
            [IO.Path]::GetFileName($baselinePath) -cnotmatch '^automation-ready-product-absent-[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\.json$') { throw 'Baseline path.' }
        $envelope = Read-FinishArtifact $baselinePath $baselinePath
        if ($envelope.schemaVersion -ne 1 -or $envelope.vmGuid -cne $vmId.ToString('D') -or $envelope.baseline.schemaVersion -ne 1 -or
            $envelope.baseline.status -cne 'PASS' -or $envelope.baseline.phase -cne $phase -or
            $envelope.baseline.baselineReady -isnot [bool] -or -not $envelope.baseline.baselineReady) { throw 'Baseline binding.' }
        $checkpointReport = Join-Path $artifacts ('finish-checkpoint-' + [guid]::NewGuid().ToString('D') + '.json')
        if (Test-Path -LiteralPath $checkpointReport) { throw 'Report collision.' }
        $record.checkpointReportPath = $checkpointReport
        $record.stage = 'shutdown'
        $vm = Get-FixedVM
        if (@(Get-VMSnapshot -VM $vm | Where-Object Name -ceq $phase).Count) { throw 'Ready checkpoint appeared.' }
        if ($vm.State.ToString() -cne 'Running') { throw 'VM state changed.' }
        $watch = [Diagnostics.Stopwatch]::StartNew()
        $null = Stop-VM -VM $vm -AsJob -Confirm:$false
        do {
            $vm = Get-FixedVM
            $record.vmState = $vm.State.ToString()
            if ($record.vmState -ceq 'Off') { break }
            $remaining = 60 - (Get-FinishElapsed $watch)
            if ($remaining -le 0) { break }
            Start-Sleep -Milliseconds ([int][Math]::Min(250, $remaining * 1000))
        } while ($true)
        if ($record.vmState -cne 'Off' -or (Get-FinishElapsed $watch) -gt 60) {
            $record.status = 'NEEDS_HUMAN'; $record.reason = 'Shutdown deadline reached; inspect current VM state. No second shutdown was requested.'
            return [pscustomobject]$record
        }
        $record.stage = 'checkpoint'
        $record.verificationStep = 'checkpoint-invocation'
        $checkpointOutput = @(Invoke-FinishCheckpoint $Root $baselinePath $checkpointReport)
        $record.verificationStep = 'checkpoint-output'
        if ($checkpointOutput.Count -ne 1) { throw 'Checkpoint output.' }
        $checkpoint = $checkpointOutput[0] | ConvertFrom-Json
        $record.verificationStep = 'checkpoint-artifact'
        $saved = Read-FinishArtifact $checkpointReport $checkpointReport
        foreach ($checkpointEvidence in @($checkpoint, $saved)) {
            if ($checkpointEvidence.schemaVersion -ne 1 -or $checkpointEvidence.status -cne 'PASS' -or $checkpointEvidence.vmGuid -cne $vmId.ToString('D') -or $checkpointEvidence.vmName -cne $name -or $checkpointEvidence.checkpoint -cne $phase) { throw 'Checkpoint verdict.' }
        }
        $record.verificationStep = 'checkpoint-observation'
        $vm = Get-FixedVM
        $snapshots = @(Get-VMSnapshot -VM $vm | Where-Object Name -ceq $phase)
        $snapshotId = [guid]::Empty
        if ($vm.State.ToString() -cne 'Off' -or $snapshots.Count -ne 1 -or $snapshots[0].VMId -ne $vmId -or
            -not [guid]::TryParse([string]$snapshots[0].Id, [ref]$snapshotId) -or $snapshotId -eq [guid]::Empty) { throw 'Checkpoint observation.' }
        $record.verificationStep = 'complete'
        $record.checkpointId = $snapshotId.ToString('D')
        $record.status = 'PASS'; $record.stage = 'complete'; $record.reason = 'Setup checkpoint verified. VM remains off; later start and human sign-in are separate steps.'
    } catch {
        $record.reason = 'Setup stopped at the reported stage; preserve evidence for human review.'
    }
    [pscustomobject]$record
}
$result = Invoke-FinishSetup $PSScriptRoot $PreviousRunId $BeforeManifestPath
$reportRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance'))
$null = New-Item -ItemType Directory -Path $reportRoot -Force
$path = Join-Path $reportRoot ('finish-setup-' + [guid]::NewGuid().ToString('D') + '.json')
$result | Add-Member -MemberType NoteProperty -Name reportPath -Value $path
$json = $result | ConvertTo-Json -Depth 5
$stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $bytes = [Text.Encoding]::UTF8.GetBytes($json); $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
$json
