# Run inside the dedicated guest. Only inventory; no installs, trust or profile reads.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][switch]$DedicatedGuest,
    [ValidateSet('clean-windows', 'automation-ready-product-absent')][string]$Phase = 'clean-windows'
)
. (Join-Path $PSScriptRoot 'common.ps1')
if (-not $DedicatedGuest) { throw 'Dedicated guest confirmation required.' }
$computer = Get-CimInstance Win32_ComputerSystem
if ($computer.Model -ne 'Virtual Machine' -or $computer.Manufacturer -ne 'Microsoft Corporation') { throw 'This inventory is restricted to a Hyper-V guest.' }
$os = Get-CimInstance Win32_OperatingSystem
$productPackages = @(Get-AppxPackage -Name 'Skillhold*')
$productProcesses = @(Get-Process -ErrorAction Stop | Where-Object ProcessName -in @('Skillhold.Tray', 'Skillhold.Agent', 'Skillhold.Updater'))
$stateExists = Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Skillhold')
$skillRootsExist = (Test-Path -LiteralPath (Join-Path $env:USERPROFILE '.agents\skills')) -or (Test-Path -LiteralPath (Join-Path $env:USERPROFILE '.codex\skills'))
$developerPackages = @(
    foreach ($path in @('HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall')) {
        if (-not (Test-Path -LiteralPath $path -ErrorAction Stop)) { continue }
        Get-ChildItem -LiteralPath $path -ErrorAction Stop | Get-ItemProperty -ErrorAction Stop | Where-Object {
            $_.PSObject.Properties['DisplayName'] -and $_.DisplayName -match 'Microsoft \.NET (SDK|Runtime)|Microsoft ASP\.NET|Visual Studio|Windows Software Development Kit'
        } | ForEach-Object { @{ name = $_.DisplayName; version = $(if ($_.PSObject.Properties['DisplayVersion']) { $_.DisplayVersion } else { '' }) } }
    }
)
$dotnetExists = (Test-Path -LiteralPath (Join-Path $env:ProgramFiles 'dotnet\dotnet.exe')) -or ($null -ne (Get-Command dotnet.exe -ErrorAction SilentlyContinue))
$taskName = 'SkillholdAcceptance-' + [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$task = Get-ScheduledTask -ErrorAction Stop | Where-Object TaskName -eq $taskName
$absent = $productPackages.Count -eq 0 -and $productProcesses.Count -eq 0 -and -not $stateExists -and -not $skillRootsExist
$clean = $absent -and $developerPackages.Count -eq 0 -and -not $dotnetExists
$phaseReady = ($Phase -eq 'clean-windows' -and $null -eq $task) -or ($Phase -eq 'automation-ready-product-absent' -and $null -ne $task -and $task.Principal.LogonType.ToString() -eq 'Interactive' -and $task.Principal.RunLevel.ToString() -eq 'Limited')
$report = [ordered]@{
    schemaVersion = 1; phase = $Phase; collectedUtc = [DateTime]::UtcNow.ToString('o')
    status = $(if ($clean -and $phaseReady) { 'PASS' } else { 'UNVERIFIED' })
    reason = 'Inventory supports baseline naming only; no product dependency/install acceptance was run.'
    os = @{ caption = $os.Caption; version = $os.Version; build = $os.BuildNumber; architecture = $os.OSArchitecture }
    powershellVersion = $PSVersionTable.PSVersion.ToString()
    productPackageCount = $productPackages.Count; productProcessCount = $productProcesses.Count
    productStateExists = $stateExists; skillRootsExist = $skillRootsExist
    dotnetExecutablePresent = $dotnetExists; developerPackages = $developerPackages
    windowsAppRuntimePackages = @(Get-AppxPackage -Name 'Microsoft.WindowsAppRuntime*' | ForEach-Object { @{ name = $_.Name; version = $_.Version.ToString() } })
    automationTaskPresent = $null -ne $task; baselineReady = $clean -and $phaseReady
}
$path = Join-Path 'C:\SkillholdAcceptance\baselines' ($Phase + '-' + [DateTime]::UtcNow.ToString('yyyyMMddTHHmmssfffZ') + '.json')
Write-AtomicJson $path $report
$report | ConvertTo-Json -Depth 6 -Compress
