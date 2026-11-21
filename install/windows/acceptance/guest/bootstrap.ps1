# Run manually INSIDE the signed-in dedicated guest, never through PowerShell Direct.
[CmdletBinding()]
param([switch]$DedicatedGuest)
$ErrorActionPreference = 'Stop'
if (-not $DedicatedGuest) { throw 'Confirm this is the dedicated acceptance guest with -DedicatedGuest.' }
$computer = Get-CimInstance Win32_ComputerSystem
if ($computer.Model -ne 'Virtual Machine' -or $computer.Manufacturer -ne 'Microsoft Corporation') { throw 'This bootstrap is restricted to a Hyper-V guest.' }
if ([Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0 -or -not [Environment]::UserInteractive) { throw 'Run inside the signed-in guest desktop.' }
$worker = Join-Path $PSScriptRoot 'worker.ps1'
if ($worker -ine 'C:\SkillholdAcceptance\guest\worker.ps1') { throw 'Stage the reviewed bundle at C:\SkillholdAcceptance\guest first.' }
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument ('-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File "' + $worker + '"')
$trigger = New-ScheduledTaskTrigger -AtLogOn -User $sid
$principal = New-ScheduledTaskPrincipal -UserId $sid -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
$name = 'SkillholdAcceptance-' + $sid
$existing = Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction SilentlyContinue
if ($existing) {
    $principalId = [string]$existing.Principal.UserId
    $principalSid = $(if ($principalId -match '^S-1-') { [Security.Principal.SecurityIdentifier]::new($principalId).Value }
        else { [Security.Principal.NTAccount]::new($principalId).Translate([Security.Principal.SecurityIdentifier]).Value })
    if (@($existing.Actions).Count -ne 1 -or $existing.Actions[0].Execute -ine $action.Execute -or
        $existing.Actions[0].Arguments -cne $action.Arguments -or $principalSid -cne $sid -or
        $existing.Principal.LogonType.ToString() -ne 'Interactive' -or
        $existing.Principal.RunLevel.ToString() -ne 'Limited') { throw 'Existing task differs; preserve it and inspect manually.' }
} else { $null = Register-ScheduledTask -TaskName $name -TaskPath '\' -Action $action -Trigger $trigger -Principal $principal -Settings $settings }
Start-ScheduledTask -TaskName $name -TaskPath '\'
Write-Host 'Interactive guest worker registered and started. Keep this dedicated guest signed in and unlocked.'
