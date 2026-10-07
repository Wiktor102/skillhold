[CmdletBinding()]
param(
    [ValidateSet('stop', 'switch', 'start', 'launch')][string]$Action,
    [string]$InstallRoot,
    [string]$DataRoot,
    [string]$Version
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'WindowsLifecycle.ps1')
$paths = Get-SkillholdWindowsPaths -InstallRoot $InstallRoot -DataRoot $DataRoot
Assert-SkillholdInstallRootOwnership -Paths $paths
if ($Action -eq 'launch') {
    $task = Get-ScheduledTask -TaskPath $paths.TaskPath -TaskName 'Updater' -ErrorAction Stop
    if (-not (Test-SkillholdUpdaterTaskOwnership -Task $task -Paths $paths)) { throw 'Unrelated updater task registration.' }
    Start-ScheduledTask -TaskPath $paths.TaskPath -TaskName 'Updater'
    exit 0
}

# Existing helpers verify the current user's principal, action and owned task marker.
foreach ($name in @($script:SkillholdBackgroundTaskName, $script:SkillholdTrayTaskName)) {
    $task = Get-SkillholdTask -Paths $paths -Name $name
    if ($null -eq $task) { throw 'Owned lifecycle task is missing.' }
    if (-not (Test-SkillholdTaskOwnership -Task $task -Paths $paths -Name $name)) { throw 'Unrelated task registration.' }
}
switch ($Action) {
    'stop' {
        foreach ($name in @($script:SkillholdBackgroundTaskName, $script:SkillholdTrayTaskName)) {
            Stop-ScheduledTask -TaskPath $paths.TaskPath -TaskName $name -ErrorAction Stop
        }
    }
    'switch' {
        Set-SkillholdCurrentVersion -Paths $paths -Version $Version
        Register-SkillholdTasks -Paths $paths -Version $Version
    }
    'start' { Start-SkillholdTasks -Paths $paths | Out-Null }
}
