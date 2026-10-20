# Run the root apphost only in an explicit disposable signed-in Windows account.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Executable,
    [Parameter(Mandatory = $true)][string]$DisposableRoot,
    [Parameter(Mandatory = $true)][switch]$DisposableAccount
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:OS -ne 'Windows_NT') { throw 'This regression requires a native Windows desktop.' }
if (-not $DisposableAccount) { throw 'A disposable Windows account is required.' }
$defaultState = Join-Path $env:LOCALAPPDATA 'Skillhold'
if (Test-Path -LiteralPath $defaultState) { throw 'Refusing to run against existing Skillhold state.' }
if (Get-Process -Name Skillhold.Tray, Skillhold.Agent -ErrorAction SilentlyContinue) { throw 'Refusing to run beside existing product processes.' }
$Executable = (Resolve-Path -LiteralPath $Executable).Path
$DisposableRoot = [System.IO.Path]::GetFullPath($DisposableRoot)
if (Test-Path -LiteralPath $DisposableRoot) { throw 'DisposableRoot must be a new directory owned only by this regression.' }
if ($DisposableRoot.Contains('"')) { throw 'DisposableRoot cannot contain a quote.' }
New-Item -ItemType Directory -Path $DisposableRoot | Out-Null
$config = Join-Path $DisposableRoot 'config'
$data = Join-Path $DisposableRoot 'data'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class SkillholdHelpDialog {
    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
}
'@
function Assert-NoStartup {
    if ((Test-Path -LiteralPath $defaultState) -or (Test-Path -LiteralPath $config) -or (Test-Path -LiteralPath $data)) {
        throw 'Help created application state or retained activation ownership.'
    }
    if (Get-Process -Name Skillhold.Agent -ErrorAction SilentlyContinue) { throw 'Help started an agent.' }
}
$process = $null
try {
    foreach ($option in @('--help', '-h')) {
        $arguments = '--startup --config-root "' + $config + '" --data-root "' + $data + '" ' + $option
        $process = Start-Process -FilePath $Executable -ArgumentList $arguments -PassThru
        $condition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ProcessIdProperty, $process.Id)
        $deadline = [DateTime]::UtcNow.AddSeconds(20)
        $dialog = $null
        do {
            Assert-NoStartup
            $process.Refresh()
            if ($process.HasExited) { throw 'Help exited before showing its native dialog.' }
            $dialog = [System.Windows.Automation.AutomationElement]::RootElement.FindFirst([System.Windows.Automation.TreeScope]::Children, $condition)
            if ($null -ne $dialog) { break }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($null -eq $dialog -or $dialog.Current.Name -ne 'Skillhold help') { throw 'Expected the help dialog, not a startup error or XAML window.' }
        $textCondition = New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::Text)
        $texts = @($dialog.FindAll([System.Windows.Automation.TreeScope]::Descendants, $textCondition) | ForEach-Object { $_.Current.Name })
        if (-not (($texts -join "`n").Contains('The tray runs independently of background sync.'))) { throw 'Help content was not displayed.' }
        # WM_COMMAND/IDOK targets only this process's verified dialog. Bound the send
        # so a broken or hung application cannot leave the regression waiting forever.
        [UIntPtr]$result = [UIntPtr]::Zero
        $sent = [SkillholdHelpDialog]::SendMessageTimeout([IntPtr]$dialog.Current.NativeWindowHandle, 0x111, [UIntPtr]1, [IntPtr]::Zero, 2, 2000, [ref]$result)
        if ($sent -eq [IntPtr]::Zero) { throw 'Help dialog did not accept bounded dismissal.' }
        if (-not $process.WaitForExit(10000)) { throw 'Help retained a resident process after dismissal.' }
        if ($process.ExitCode -ne 0) { throw 'Help returned a failure exit code.' }
        Assert-NoStartup
        if (Get-Process -Name Skillhold.Tray -ErrorAction SilentlyContinue) { throw 'Help left a tray owner running.' }
        $process.Dispose()
        $process = $null
    }
    Write-Host 'Native --help and -h displayed help and exited without config/data, activation state, resident tray or running agent.'
} finally {
    if ($null -ne $process) {
        if (-not $process.HasExited) { $process.Kill(); $null = $process.WaitForExit(5000) }
        $process.Dispose()
    }
    Remove-Item -LiteralPath $DisposableRoot -Recurse -Force
    # Never remove default account state. If a regression created it, retain it
    # for diagnosis and discard the disposable account after the failed test.
}
