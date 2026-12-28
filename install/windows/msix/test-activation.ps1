# Run only in a disposable signed-in Windows account with no Skillhold state.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][switch]$DisposableAccount,
    [string]$NotificationActivationClient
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
# PowerShell 5.1 can retain a TEMP 8.3 alias that the app's .NET runtime expands.
$config = (Get-Item -LiteralPath $config).FullName
$data = (Get-Item -LiteralPath $data).FullName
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
    # A naked AppNotificationActivated marker supplies no COM callback/payload.
    # App SDK waits for Activate; it is not a valid ordinary duplicate launch.
    foreach ($activation in @('', $arguments, '--startup')) {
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
    # The Start menu and App Installer launch by app ID. Windows hands that launch to
    # the running tray differently from a direct start of the executable above.
    $package = Get-AppxPackage -Name 'Skillhold*' | Where-Object { $_.InstallLocation -eq (Split-Path -Parent $Executable) }
    if ($package) {
        $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        Start-Sleep -Seconds 1
        Start-Process -FilePath explorer.exe -ArgumentList ('shell:AppsFolder\' + $package.PackageFamilyName + '!Skillhold')
        $deadline = [DateTime]::UtcNow.AddSeconds(30)
        do {
            Start-Sleep -Milliseconds 250
            $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
            $reopened = $null -ne $window -and -not $window.Current.IsOffscreen
        } while (-not $reopened -and [DateTime]::UtcNow -lt $deadline)
        if (-not $reopened) { throw 'A Start menu launch did not reopen the window of the running tray.' }
        Assert-OneOwner $owner.Id
        Assert-TestContext
        Write-Host 'A Start menu launch reopened the window of the running tray.'
    }
    if (Get-Process -Name Skillhold.Agent -ErrorAction SilentlyContinue) { throw 'Unpaired activation unexpectedly launched an agent.' }
    Write-Host 'Unpaired root-apphost XAML load, close/reopen and duplicate argumentless/explicit-root/startup routing passed.'
    Write-Host 'A naked ----AppNotificationActivated: marker supplies no notification proof. Its prior timeout/error-dialog observation remains failure evidence, not a passed notification test.'
    if ($NotificationActivationClient) {
        $window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close()
        $fixture = Join-Path $PSScriptRoot '../../../tests/native-windows/notification-activation-client/invoke.ps1'
        $packages = @(Get-AppxPackage -Name Skillhold.Development)
        if ($packages.Count -ne 1) { throw 'Expected exactly one current-user Development package for COM acceptance.' }
        & $fixture -Client $NotificationActivationClient -ExpectedPackageFullName $packages[0].PackageFullName -ExpectedInstallRoot $packages[0].InstallLocation -ExpectedExecutable $Executable -Aumid ($packages[0].PackageFamilyName + '!Skillhold')
        Assert-OneOwner $owner.Id
        Assert-TestContext
        # COM can return before the queued UI action executes on the dispatcher.
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
            $ready = $null -ne $window -and -not $window.Current.IsOffscreen -and $null -ne $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $headingCondition) -and $null -ne $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCondition)
            if ($ready) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if (-not $ready) { throw 'Warm COM callback did not expose the actual pairing XAML/input.' }
        if (Get-Process -Name Skillhold.Agent -ErrorAction SilentlyContinue) { throw 'Unpaired COM activation unexpectedly launched an agent.' }
        Write-Host 'Warm OS-registered COM launch/callback handshake passed. This is not proof of toast delivery or a genuine notification click.'
        $previousOwner = $owner.Id
        $owner.Kill()
        if (-not $owner.WaitForExit(10000)) { throw 'Owned UI did not exit before the cold COM process trial.' }
        & $fixture -Client $NotificationActivationClient -ExpectedPackageFullName $packages[0].PackageFullName -ExpectedInstallRoot $packages[0].InstallLocation -ExpectedExecutable $Executable -Aumid ($packages[0].PackageFamilyName + '!Skillhold')
        $owners = @(Get-TestTray)
        if ($owners.Count -ne 1 -or $owners[0].Id -eq $previousOwner) { throw 'Cold COM activation did not create one new owned UI process.' }
        $owner = $owners[0]
        Assert-OneOwner $owner.Id
        Assert-TestContext
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $owner.Id)
        $deadline = [DateTime]::UtcNow.AddSeconds(15)
        do {
            $window = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
            $ready = $null -ne $window -and -not $window.Current.IsOffscreen -and $null -ne $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $headingCondition) -and $null -ne $window.FindFirst([System.Windows.Automation.TreeScope]::Descendants, $editCondition)
            if ($ready) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if (-not $ready) { throw 'Cold COM activation did not expose the actual pairing XAML/input.' }
        if (Get-Process -Name Skillhold.Agent -ErrorAction SilentlyContinue) { throw 'Unpaired cold COM unexpectedly launched an agent.' }
        Write-Host 'Cold OS-registered COM launch/callback and new root UI owner passed after forced termination of the prior test owner. Graceful Quit and genuine toast clicks remain separate gates.'
    } else {
        Write-Host 'Native COM callback acceptance was not run. Supply -NotificationActivationClient with the separately built fixture apphost.'
    }
    Write-Host 'Genuine toast delivery/clicks, actual sign-in, tray keyboard/Explorer behavior and enrolled-agent survival remain separate desktop gates.'
} finally {
    foreach ($tray in Get-TestTray) {
        $tray.Kill()
        if (-not $tray.WaitForExit(30000)) { throw "Test tray PID $($tray.Id) did not exit within 30 seconds." }
    }
    Remove-Item -LiteralPath $root -Recurse -Force -ErrorAction SilentlyContinue
    # The initial guard guarantees this account had no retained product state.
    Remove-Item -LiteralPath $defaultState -Recurse -Force -ErrorAction SilentlyContinue
}
