# Caller owns account/activation authorization and product cleanup. This script
# only validates the target and bounds the external callback client lifetime.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Client,
    [Parameter(Mandatory = $true)][string]$ExpectedPackageFullName,
    [Parameter(Mandatory = $true)][string]$ExpectedInstallRoot,
    [Parameter(Mandatory = $true)][string]$ExpectedExecutable,
    [Parameter(Mandatory = $true)][string]$Aumid
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    throw 'Notification COM acceptance requires an unelevated desktop. Windows App SDK does not register notification activation for elevated apps.'
}
$clsid = '8e6154a1-9b42-4cf4-9c26-91f72d711c48'
$packages = @(Get-AppxPackage)
if (@($packages | Where-Object { $_.Name -eq 'Skillhold' }).Count -ne 0) { throw 'Refusing COM activation beside a Production package.' }
$development = @($packages | Where-Object { $_.Name -eq 'Skillhold.Development' })
if ($development.Count -ne 1 -or $development[0].PackageFullName -cne $ExpectedPackageFullName) { throw 'Current-user Development package differs from the explicitly owned package.' }
$package = $development[0]
$root = (Resolve-Path -LiteralPath $ExpectedInstallRoot).Path.TrimEnd('\')
$exe = (Resolve-Path -LiteralPath $ExpectedExecutable).Path
if ($root -ine $package.InstallLocation.TrimEnd('\') -or $exe -ine (Join-Path $root 'Skillhold.Tray.exe')) { throw 'Expected installed root/executable does not match the owned package.' }
if ($Aumid -cne ($package.PackageFamilyName + '!Skillhold')) { throw 'Explicit AUMID does not match the owned package family/application.' }
# Read only the owned manifest. Fixed-CLSID ownership is checked against the
# machine and merged packaged COM catalogs below, independent of stale packages.
& {
    $manifest = Get-AppxPackageManifest -Package $ExpectedPackageFullName -ErrorAction Stop
    $classes = @($manifest.SelectNodes('//*[local-name()="Class"]') | Where-Object { $_.GetAttribute('Id').Trim('{}') -ieq $clsid })
    $toasts = @($manifest.SelectNodes('//*[local-name()="ToastNotificationActivation"]') | Where-Object { $_.GetAttribute('ToastActivatorCLSID').Trim('{}') -ieq $clsid })
    if ($classes.Count -gt 0 -or $toasts.Count -gt 0) {
        if ($classes.Count -ne 1 -or $toasts.Count -ne 1) { throw 'Expected exactly one matching COM class and toast activator.' }
        $server = $classes[0].ParentNode
        $application = $server.ParentNode.ParentNode.ParentNode.ParentNode
        if ($server.LocalName -ne 'ExeServer' -or $server.GetAttribute('Executable') -cne 'Skillhold.Tray.exe' -or $server.GetAttribute('Arguments') -cne '----AppNotificationActivated:' -or $application.LocalName -ne 'Application' -or $application.GetAttribute('Id') -cne 'Skillhold' -or $application.GetAttribute('Executable') -cne 'Skillhold.Tray.exe') { throw 'Owned manifest COM/application executable or arguments differ from the expected root apphost.' }
    }
    else { throw 'The owned Development manifest does not wire the notification CLSID.' }
}
# ClassIndex is an OS implementation detail used only by this acceptance fixture.
# An absent, unreadable or changed catalog shape must refuse activation.
$indexPath = "Software\Classes\PackagedCom\ClassIndex\{$clsid}"
foreach ($hive in @([Microsoft.Win32.RegistryHive]::LocalMachine, [Microsoft.Win32.RegistryHive]::ClassesRoot)) {
    $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive, [Microsoft.Win32.RegistryView]::Registry64)
    try {
        $path = if ($hive -eq [Microsoft.Win32.RegistryHive]::ClassesRoot) { "PackagedCom\ClassIndex\{$clsid}" } else { $indexPath }
        $index = $base.OpenSubKey($path, $false)
        try {
            if ($null -eq $index) { throw 'Required packaged COM ClassIndex is absent.' }
            $owners = @($index.GetSubKeyNames())
            if ($index.ValueCount -ne 0 -or $owners.Count -ne 1 -or $owners[0] -cne $ExpectedPackageFullName) { throw 'Packaged COM ClassIndex is not the exact sole owned package shape.' }
        } finally { if ($null -ne $index) { $index.Dispose() } }
    } finally { $base.Dispose() }
}
foreach ($view in @([Microsoft.Win32.RegistryView]::Registry64, [Microsoft.Win32.RegistryView]::Registry32)) {
    foreach ($hive in @([Microsoft.Win32.RegistryHive]::CurrentUser, [Microsoft.Win32.RegistryHive]::ClassesRoot)) {
        $base = [Microsoft.Win32.RegistryKey]::OpenBaseKey($hive, $view)
        try {
            $path = if ($hive -eq [Microsoft.Win32.RegistryHive]::CurrentUser) { "Software\Classes\CLSID\{$clsid}" } else { "CLSID\{$clsid}" }
            $registration = $base.OpenSubKey($path, $false)
            try {
                if ($null -ne $registration) { throw 'Traditional CLSID registration could override packaged COM ownership.' }
            } finally { if ($null -ne $registration) { $registration.Dispose() } }
        } finally { $base.Dispose() }
    }
}
$Client = (Resolve-Path -LiteralPath $Client).Path
$process = Start-Process -FilePath $Client -ArgumentList $Aumid -PassThru -WindowStyle Hidden
$clientStartTime = $null
try {
    $clientStartTime = $process.StartTime.ToUniversalTime().Ticks
    if ($process.Path -ine $Client) { throw 'Started callback client executable differs from the owned client.' }
    if (-not $process.WaitForExit(30000)) { throw 'COM activation client exceeded 30 seconds. Product state must be inspected by the caller.' }
    if ($process.ExitCode -ne 0) { throw "COM activation client failed with exit code $($process.ExitCode)." }
} finally {
    if (-not $process.HasExited) {
        $current = Get-Process -Id $process.Id -ErrorAction SilentlyContinue
        if ($null -ne $current) {
            try {
                if ($current.StartTime.ToUniversalTime().Ticks -eq $clientStartTime -and $current.Path -ieq $Client) { $current.Kill() }
                else { throw 'Refusing callback cleanup because PID start time/executable ownership differs.' }
            } finally { $current.Dispose() }
        }
    }
    $process.Dispose()
}
Write-Host 'Fixed-CLSID OS COM launch/callback completed for the explicitly owned Development AUMID. Genuine toast delivery/click remains unverified.'
