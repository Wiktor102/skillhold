# Guided acceptance after pairing ONLY to a disposable server with synthetic skills.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][string]$ConfigRoot,
    [Parameter(Mandatory = $true)][string]$DataRoot,
    [Parameter(Mandatory = $true)][int]$AgentProcessId,
    [Parameter(Mandatory = $true)][string]$EvidencePath,
    [Parameter(Mandatory = $true)][switch]$DisposableAccount
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $DisposableAccount) { throw 'Use a disposable enrolled Windows account and synthetic skills only.' }
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$agent = Get-Process -Id $AgentProcessId -ErrorAction Stop
if ($agent.ProcessName -ne 'Skillhold.Agent') { throw 'Expected the separately running test agent PID.' }
$results = [ordered]@{ os = [Environment]::OSVersion.VersionString; executable = $Executable; agentPid = $agent.Id; checks = @() }
function Confirm-Gate([string]$Name, [string]$Instruction) {
    Write-Host $Instruction
    $answer = Read-Host "$Name evidence file or observation, or UNVERIFIED"
    $script:results.checks += @{ name = $Name; evidence = $answer; passed = -not [string]::IsNullOrWhiteSpace($answer) -and $answer -ne 'UNVERIFIED' }
    $agent.Refresh()
    if ($agent.HasExited) { throw "Agent exited during $Name." }
    $script:results | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $EvidencePath -Encoding UTF8
}
$arguments = '--config-root "' + $ConfigRoot + '" --data-root "' + $DataRoot + '"'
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
Confirm-Gate 'quit-agent-survival' 'Select Quit tray through its real context menu. Verify no Skillhold.Tray process remains, then edit a synthetic shared skill on the disposable peer and observe this same agent apply it. Record server/device revision and destination hash.'
if (Get-Process -Name Skillhold.Tray -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $Executable }) { throw 'Quit tray left the UI process running.' }
Confirm-Gate 'startup' 'Enable/disable Start at sign-in, sign out/in, and inspect real StartupTask behavior. Test user/policy restrictions and startup failures independently of session sync. Fully logged-out sync is unsupported.'
Confirm-Gate 'visual-accessibility' 'Capture both windows in light/dark/high contrast on Windows 10 build 19041 and Windows 11, keyboard/Narrator names and focus, 100/150/200% DPI and mixed monitors, text scaling, small work area and long errors.'
Confirm-Gate 'explorer' 'Restart Explorer in this disposable session. Verify exactly one icon returns, keyboard menu access and correct icon size on taskbar DPI changes.'
Write-Host 'Evidence recorded. Review observations and screenshots; this guided script cannot establish visual or accessibility correctness itself.'
