# Run only in a disposable signed-in Windows account with no Skillhold state.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][switch]$DisposableAccount
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if (-not $DisposableAccount) { throw 'A disposable Windows account is required.' }
$defaultState = Join-Path $env:LOCALAPPDATA 'Skillhold'
if (Test-Path -LiteralPath $defaultState) { throw 'Refusing to run against existing Skillhold state.' }
if (Get-Process -Name Skillhold.Tray, Skillhold.Agent -ErrorAction SilentlyContinue) { throw 'Refusing to run beside existing product processes.' }
$Executable = (Resolve-Path -LiteralPath $Executable).Path
& (Join-Path $PSScriptRoot 'test-help.ps1') -Executable $Executable -DisposableRoot (Join-Path $env:TEMP ('skillhold-help-' + [guid]::NewGuid().ToString('N'))) -DisposableAccount
$root = Join-Path $env:TEMP ('skillhold-activation-' + [guid]::NewGuid().ToString('N'))
$config = Join-Path $root 'config'
$data = Join-Path $root 'data'
New-Item -ItemType Directory -Path $config, $data -Force | Out-Null
function Get-TestTray {
    @(Get-Process -Name Skillhold.Tray -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $Executable })
}
function Assert-TestContext {
    $records = @(Get-ChildItem -LiteralPath (Join-Path $defaultState 'tray/activations') -Filter '*.json' -ErrorAction Stop)
    if ($records.Count -ne 1) { throw 'Expected exactly one retained installation context.' }
    $context = Get-Content -LiteralPath $records[0].FullName -Raw | ConvertFrom-Json
    if ($context.ConfigRoot -ne $config -or $context.DataRoot -ne $data) { throw 'Activation lost the isolated custom roots.' }
}
function Assert-OneOwner([int]$OwnerId) {
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        $owners = @(Get-TestTray)
        if ($owners.Count -eq 1 -and $owners[0].Id -eq $OwnerId) { return }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    throw 'Activation did not return to the original single UI owner.'
}
try {
    $arguments = '--config-root "' + $config + '" --data-root "' + $data + '"'
    $owner = Start-Process -FilePath $Executable -ArgumentList $arguments -PassThru
    Start-Sleep -Seconds 5
    Assert-OneOwner $owner.Id
    Assert-TestContext
    # Confirm this is a real XAML window, rather than an alive error/headless process.
    Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
    $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $owner.Id)
    $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
    if ($null -eq $window) { throw 'No native first-run window was exposed.' }
    $headingCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::NameProperty, 'Set up Skillhold')
    $heading = $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $headingCondition)
    if ($null -eq $heading) { throw 'The root apphost did not load the product pairing XAML. An error dialog is not acceptance.' }
    $editCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Edit)
    if ($null -eq $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCondition)) { throw 'Pairing XAML input control did not load.' }
    $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
    Assert-OneOwner $owner.Id
    foreach ($activation in @('', $arguments, '--startup', '----AppNotificationActivated:')) {
        $launch = @{ FilePath = $Executable; PassThru = $true }
        if ($activation) { $launch.ArgumentList = $activation }
        $secondary = Start-Process @launch
        if (-not $secondary.WaitForExit(20000)) { throw 'Secondary activation process did not exit.' }
        if ($secondary.ExitCode -ne 0) { throw 'Secondary activation reported failure.' }
        Assert-OneOwner $owner.Id
        Assert-TestContext
    }
    # A normal relaunch should reopen the retained pairing window.
    $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
    if ($null -eq $window -or $window.Current.IsOffscreen) { throw 'Relaunch did not reopen a native window.' }
    if (Get-Process -Name Skillhold.Agent -ErrorAction SilentlyContinue) { throw 'Unpaired activation unexpectedly launched an agent.' }
    Write-Host 'Unpaired root-apphost XAML load, close/reopen and duplicate argumentless/explicit-root/startup/toast-marker routing passed.'
    Write-Host 'Actual sign-in and COM toast delivery, tray keyboard/Explorer behavior and enrolled-agent survival remain separate desktop gates.'
} finally {
    Get-TestTray | Stop-Process -Force -ErrorAction SilentlyContinue
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    # The initial guard guarantees this account had no retained product state.
    Remove-Item -LiteralPath $defaultState -Recurse -Force -ErrorAction SilentlyContinue
}
