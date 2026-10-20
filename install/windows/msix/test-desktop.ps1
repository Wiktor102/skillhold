# Guided acceptance after pairing ONLY to a disposable server with synthetic skills.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][string]$ConfigRoot,
    [Parameter(Mandatory = $true)][string]$DataRoot,
    [Parameter(Mandatory = $true)][int]$AgentProcessId,
    [Parameter(Mandatory = $true)][string]$EvidencePath,
    [ValidateSet('Session', 'ResumeSignIn')][string]$Phase = 'Session',
    [Parameter(Mandatory = $true)][switch]$DisposableAccount
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $DisposableAccount) { throw 'Use a disposable enrolled Windows account and synthetic skills only.' }
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$ConfigRoot = (Resolve-Path -LiteralPath $ConfigRoot).Path
$DataRoot = (Resolve-Path -LiteralPath $DataRoot).Path
$userSid = [System.Security.Principal.WindowsIdentity]::GetCurrent().User.Value
# Evidence must stay in this disposable user's local profile. Reject links before any write.
$evidenceRoot = [IO.Path]::Combine([Environment]::GetFolderPath('LocalApplicationData'), 'Skillhold.DesktopAcceptance')
$EvidencePath = [IO.Path]::GetFullPath($EvidencePath)
if (-not $EvidencePath.StartsWith($evidenceRoot + '\', [StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetExtension($EvidencePath) -ne '.json') {
    throw "EvidencePath must be a JSON file below $evidenceRoot."
}
$ancestor = $EvidencePath
while ($ancestor) {
    if (Test-Path -LiteralPath $ancestor) {
        if ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Evidence path cannot contain reparse points.' }
    }
    $ancestor = [IO.Path]::GetDirectoryName($ancestor)
}
$agent = Get-Process -Id $AgentProcessId -ErrorAction Stop
$agentExecutable = Join-Path (Split-Path -Parent $Executable) 'Skillhold.Agent.exe'
if ($agent.ProcessName -ne 'Skillhold.Agent' -or $agent.Path -ine $agentExecutable) { throw 'Expected the separately running test agent from this installation.' }
$agentStarted = $agent.StartTime.ToUniversalTime().ToString('o')
$sessionCheckNames = @('close-reopen', 'activation', 'quit-agent-survival', 'startup-before-signout')
function Convert-CheckpointTime($Value) {
    if ($Value -is [DateTimeOffset]) { return $Value.ToUniversalTime() }
    if ($Value -is [datetime]) {
        if ($Value.Kind -eq [DateTimeKind]::Unspecified) { throw 'Timestamp must have a timezone.' }
        return [DateTimeOffset]::new($Value.ToUniversalTime())
    }
    if ($Value -is [string]) {
        if ($Value -cnotmatch '(Z|[+-][0-9]{2}:[0-9]{2})$') { throw 'Timestamp must have a timezone.' }
        return [DateTimeOffset]::ParseExact($Value, 'o', [Globalization.CultureInfo]::InvariantCulture).ToUniversalTime()
    }
    throw 'Invalid timestamp type.'
}
function Read-SignInCheckpoint([string]$Path, [datetime]$CurrentAgentStart) {
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf) -or (Get-Item -LiteralPath $Path).Length -gt 32768) { throw 'Missing or oversized checkpoint; nothing was written.' }
    try {
        $jsonOptions = @{}
        if ((Get-Command ConvertFrom-Json).Parameters.ContainsKey('DateKind')) { $jsonOptions.DateKind = 'String' }
        $saved = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json @jsonOptions
        $fields = @('version', 'phase', 'os', 'executable', 'configRoot', 'dataRoot', 'userSid', 'agentExecutable', 'agentPid', 'agentStartedUtc', 'checkpointUtc', 'checks')
        if (@($saved.PSObject.Properties).Count -ne $fields.Count -or
            @($saved.PSObject.Properties.Name | Where-Object { $_ -cnotin $fields }).Count -ne 0 -or
            $saved.os -isnot [string] -or $saved.os.Length -gt 500 -or $saved.checks -isnot [array]) { throw 'Invalid report shape.' }
        foreach ($field in @('executable', 'configRoot', 'dataRoot', 'userSid', 'agentExecutable')) {
            if ($saved.$field -isnot [string]) { throw 'Invalid binding type.' }
        }
        if (($saved.version -isnot [int] -and $saved.version -isnot [long]) -or $saved.version -ne 1 -or $saved.phase -cne 'awaiting-signin' -or
            $saved.executable -ine $Executable -or $saved.configRoot -ine $ConfigRoot -or
            $saved.dataRoot -ine $DataRoot -or $saved.userSid -cne $userSid -or
            $saved.agentExecutable -ine $agentExecutable -or $saved.checks.Count -ne 4 -or
            ($saved.agentPid -isnot [int] -and $saved.agentPid -isnot [long]) -or $saved.agentPid -le 0 -or $saved.agentPid -gt [int]::MaxValue) { throw 'Binding mismatch.' }
        $checkpointTime = Convert-CheckpointTime $saved.checkpointUtc
        $oldStart = Convert-CheckpointTime $saved.agentStartedUtc
        if ($checkpointTime -lt $oldStart -or $checkpointTime -gt [DateTimeOffset]::UtcNow -or $CurrentAgentStart.ToUniversalTime() -le $checkpointTime.UtcDateTime) { throw 'Resume requires a newly started agent after the checkpoint.' }
        for ($i = 0; $i -lt 4; $i++) {
            $check = $saved.checks[$i]
            if ($check.name -cne $sessionCheckNames[$i] -or $check.evidence -isnot [string] -or
                $check.evidence.Length -gt 2000 -or $check.passed -isnot [bool] -or
                $check.passed -ne ($check.evidence -cne 'UNVERIFIED' -and -not [string]::IsNullOrWhiteSpace($check.evidence))) { throw 'Invalid observation.' }
        }
        foreach ($check in $saved.checks) {
            if (@($check.PSObject.Properties).Count -ne 3 -or
                @($check.PSObject.Properties.Name | Where-Object { $_ -cnotin @('name', 'evidence', 'passed') }).Count -ne 0) { throw 'Invalid observation shape.' }
        }
        # Keep reports portable when older JSON readers materialize DateTime
        # values and Windows PowerShell serializes those using its /Date/ form.
        $saved.agentStartedUtc = $oldStart.ToString('o')
        $saved.checkpointUtc = $checkpointTime.ToString('o')
        return $saved
    } catch { throw 'Malformed or mismatched sign-in checkpoint; nothing was written. Keep it for inspection and use a new report for a new run.' }
}
if ($Phase -eq 'ResumeSignIn') {
    $saved = Read-SignInCheckpoint $EvidencePath $agent.StartTime
    $results = [ordered]@{ version = 1; phase = 'resuming-signin'; os = [Environment]::OSVersion.VersionString; executable = $Executable; configRoot = $ConfigRoot; dataRoot = $DataRoot; userSid = $userSid; agentExecutable = $agentExecutable; agentPid = $saved.agentPid; agentStartedUtc = $saved.agentStartedUtc; checkpointUtc = $saved.checkpointUtc; resumedAgentPid = $agent.Id; resumedAgentStartedUtc = $agentStarted; checks = @($saved.checks) }
} else {
    if (Test-Path -LiteralPath $EvidencePath) { throw 'Evidence already exists. Choose a new report; existing evidence is never reset.' }
    $results = [ordered]@{ version = 1; phase = 'session'; os = [Environment]::OSVersion.VersionString; executable = $Executable; configRoot = $ConfigRoot; dataRoot = $DataRoot; userSid = $userSid; agentExecutable = $agentExecutable; agentPid = $agent.Id; agentStartedUtc = $agentStarted; checkpointUtc = $null; checks = @() }
}
function Save-Evidence {
    $json = $script:results | ConvertTo-Json -Depth 5
    if ([Text.Encoding]::UTF8.GetByteCount($json) -gt 32768) { throw 'Evidence exceeds 32 KiB.' }
    $null = New-Item -ItemType Directory -Path (Split-Path -Parent $EvidencePath) -Force
    $json | Set-Content -LiteralPath $EvidencePath -Encoding UTF8
}
function Confirm-Gate([string]$Name, [string]$Instruction, [switch]$RequireOriginalAgent) {
    Write-Host $Instruction
    $answer = Read-Host "$Name observation or evidence filename (no secrets/skill contents; max 2000 characters), or UNVERIFIED"
    if ([string]::IsNullOrWhiteSpace($answer)) { $answer = 'UNVERIFIED' }
    if ($answer.Length -gt 2000) { throw 'Observation too long; prior evidence retained.' }
    if ($RequireOriginalAgent) {
        $agent.Refresh()
        if ($agent.HasExited) { throw 'Original agent exited during the same-session Quit test.' }
    }
    $script:results.checks += @{ name = $Name; evidence = $answer; passed = $answer -cne 'UNVERIFIED' }
    Save-Evidence
}
$arguments = '--config-root "' + $ConfigRoot + '" --data-root "' + $DataRoot + '"'
if ($Phase -eq 'Session') {
    Start-Process -FilePath $Executable -ArgumentList $arguments
    Confirm-Gate 'close-reopen' 'Close status/preferences with X and Alt+F4, then reopen from the tray with keyboard. Confirm the same UI PID and continuing synthetic sync; record evidence.'
    foreach ($activation in @('', $arguments, '--startup', '----AppNotificationActivated:')) {
        $launch = @{ FilePath = $Executable; PassThru = $true }
        if ($activation) { $launch.ArgumentList = $activation }
        $secondary = Start-Process @launch
        Start-Sleep -Seconds 3
        $owners = @(Get-Process -Name Skillhold.Tray -ErrorAction Stop | Where-Object { $_.Path -eq $Executable })
        if ($owners.Count -ne 1) { throw 'Duplicate activation did not retain one UI process.' }
    }
    Confirm-Gate 'activation' 'Verify one icon/broker and retained custom roots after duplicate launches. Click a real warm toast, Quit tray, then click a real cold toast. Record activation kind and UI/agent PIDs. Marker invocation alone does not pass this gate.'
    Confirm-Gate 'quit-agent-survival' 'Select Quit tray through its real context menu. Verify no Skillhold.Tray process remains, then edit a synthetic shared skill on the disposable peer and observe this same agent apply it. Record server/device revision and destination hash.' -RequireOriginalAgent
    if (Get-Process -Name Skillhold.Tray -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $Executable }) { throw 'Quit tray left the UI process running.' }
    Start-Process -FilePath $Executable -ArgumentList $arguments
    Confirm-Gate 'startup-before-signout' 'Choose the Start at sign-in state for this trial and re-read its actual state. Record expected enabled/disabled behavior, package/startup identity, roots, and any user/policy restrictions or read/change failures. Do NOT sign out yet. Unavailable checks are UNVERIFIED.'
    $results.phase = 'awaiting-signin'
    $results.checkpointUtc = [DateTimeOffset]::UtcNow.ToString('o')
    Save-Evidence
    Write-Host 'Checkpoint saved. This script now exits. Sign out/in manually, observe startup BEFORE manual tray/session launch, then run -Phase ResumeSignIn with this report, identical paths and the NEW agent PID. If startup is disabled, record the absence first, then start session sync manually to obtain the new PID. No runtime survives logout by this test contract.'
    return
}
# Do not launch the tray before recording what Windows actually started.
Confirm-Gate 'startup-after-signin' 'Record actual sign-in behavior against the saved expectation, current StartupTask/package/executable identity, UI and NEW agent PIDs, config/data roots and synthetic sync revision/hash. Identify manual launches explicitly. Confirm a real sign-out/in occurred; a newer PID alone proves no sign-in. Missing startup, identity or policy checks are UNVERIFIED.'
Start-Process -FilePath $Executable -ArgumentList $arguments
Confirm-Gate 'visual-accessibility' 'Capture both windows in light/dark/high contrast on Windows 10 build 19041 and Windows 11, keyboard/Narrator names and focus, 100/150/200% DPI and mixed monitors, text scaling, small work area and long errors.'
Confirm-Gate 'explorer' 'Restart Explorer in this disposable session. Verify exactly one icon returns, keyboard menu access and correct icon size on taskbar DPI changes.'
$results.phase = 'complete'
Save-Evidence
Write-Host 'Evidence recorded. Complete means the guided phases ended, not that all checks passed. Review observations and UNVERIFIED checks; this script cannot establish desktop correctness itself.'
