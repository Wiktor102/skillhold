# Run by the human operator in an elevated Windows PowerShell console.
# Authentication is local and interactive; credentials never enter evidence.
[CmdletBinding()]
param(
    [ValidateSet('Stage', 'Smoke', 'Resume')][string]$Phase = 'Stage',
    [string]$VMName = 'Skillhold-PR24-W11',
    [guid]$RunId,
    [Management.Automation.PSCredential]$GuestCredential
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($PSVersionTable.PSEdition -ne 'Desktop') { throw 'Run this with Windows PowerShell 5.1 powershell.exe.' }
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Open Windows PowerShell as Administrator first. The operator supplies elevation.' }
if ($Phase -eq 'Resume' -and $RunId -eq [guid]::Empty) { throw 'Resume needs the original RunId.' }
$module = Import-Module (Join-Path $PSScriptRoot 'host.psm1') -Force -PassThru
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance'))
$null = New-Item -ItemType Directory -Path $root -Force
$result = [ordered]@{ schemaVersion = 1; phase = $Phase; status = 'UNVERIFIED'; collectedUtc = [DateTime]::UtcNow.ToString('o') }
function Save-OperatorResult {
    $path = Join-Path $root ('operator-' + $Phase.ToLowerInvariant() + '-' + [guid]::NewGuid().ToString('D') + '.json')
    $result.reportPath = $path
    $json = $result | ConvertTo-Json -Depth 8
    [IO.File]::WriteAllText($path, $json)
    $json
}
$session = $null
$ownsSession = $false
$step = 'credential-entry'
try {
    if ($null -eq $GuestCredential) {
        $targetVM = Get-VM -Name $VMName
        $known = @(Get-PSSession | Where-Object {
            $_.Runspace.ConnectionInfo.GetType().FullName -eq 'System.Management.Automation.Runspaces.VMConnectionInfo' -and
            $_.Runspace.ConnectionInfo.VMGuid -eq $targetVM.Id
        } | Sort-Object Id -Descending)
        $available = @($known | Where-Object { $_.State.ToString() -eq 'Opened' -and $_.Availability.ToString() -eq 'Available' })
        if ($available.Count) { $session = $available[0]; $GuestCredential = $session.Runspace.ConnectionInfo.Credential }
        elseif ($known.Count) { $GuestCredential = $known[0].Runspace.ConnectionInfo.Credential }
    }
    if ($null -eq $GuestCredential) { $GuestCredential = Get-Credential -Message 'Dedicated Skillhold guest account with a nonempty password. Credentials stay in this host process.' }
    if ($null -eq $GuestCredential -or $GuestCredential.Password.Length -eq 0) {
        $result.status = 'NEEDS_HUMAN'
        $result.reason = 'A nonempty dedicated guest password is required. Set it manually inside the guest, then retry credential entry locally. No connection attempted.'
        Save-OperatorResult
        return
    }
    # Creating/authenticating the session is a human gate, outside scenario deadlines.
    $step = 'connect'
    if ($null -eq $session) { $session = New-PSSession -VMName $VMName -Credential $GuestCredential; $ownsSession = $true }
    $step = 'guest-exchange'
    if ($Phase -eq 'Stage') {
        $sid = & $module { param($s) Invoke-GuestExchange $s { [Security.Principal.WindowsIdentity]::GetCurrent().User.Value } @() 10 } $session
        $staged = Initialize-SkillholdGuest -Session $session -GuestUserSid $sid
        $result.staging = $staged
        if ($staged.status -eq 'NEEDS_HUMAN') {
            $result.baseline = Get-SkillholdBaseline -Session $session -Phase clean-windows
            $result.status = 'NEEDS_HUMAN'
            $result.reason = 'Review clean baseline. Shut down guest normally and save clean-windows checkpoint before registering the desktop worker.'
        }
    } else {
        if ($Phase -eq 'Resume') { $smoke = Resume-SkillholdScenario -Session $session -RunId $RunId }
        else { $smoke = Invoke-SkillholdScenario -Session $session }
        $result.smoke = $smoke
        $result.status = $smoke.status
        if ($smoke.status -eq 'PASS') { $result.baseline = Get-SkillholdBaseline -Session $session -Phase automation-ready-product-absent }
    }
    Save-OperatorResult
} catch {
    $result.status = $(if ($step -in @('credential-entry', 'connect')) { 'NEEDS_HUMAN' } else { 'UNVERIFIED' })
    $result.step = $step
    # Do not serialize exception messages, usernames or credential objects.
    $result.reason = 'Setup could not complete this step. Check guest readiness and local account credentials. No automatic retry was made.'
    Save-OperatorResult
} finally {
    # A timed-out exchange may still own the session. Do not block its verdict on teardown.
    if ($ownsSession -and $null -ne $session -and $session.Availability.ToString() -eq 'Available') { Remove-PSSession $session }
    $GuestCredential = $null
}
