# Disposable Windows CI account only. No PowerShell 7 requirement for installation.
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][switch]$DisposableAccount,
    [string]$NotificationActivationClient
)
if (-not $DisposableAccount) { throw 'A disposable Windows account is required.' }
$ErrorActionPreference = 'Stop'
$identity = 'Skillhold.Development'
if (Get-AppxPackage -Name $identity) { throw 'Refusing to replace an existing development installation.' }
$sentinel = Join-Path $env:LOCALAPPDATA ('Skillhold-native-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $sentinel | Out-Null
$marker = Join-Path $sentinel 'pending-edit.bin'
[IO.File]::WriteAllBytes($marker, [byte[]](0, 1, 127, 255))
try {
    # A changed signed payload must never install, even when its publisher is trusted.
    $tampered = Join-Path $env:TEMP ('skillhold-corrupt-' + [guid]::NewGuid().ToString('N') + '.msix')
    Copy-Item -LiteralPath $PackagePath -Destination $tampered
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::Open($tampered, [IO.Compression.ZipArchiveMode]::Update)
    try {
        $entry = $archive.GetEntry('version.json')
        $entry.Delete()
        $entry = $archive.CreateEntry('version.json')
        $writer = New-Object IO.StreamWriter($entry.Open())
        try { $writer.Write('{"version":"synthetic-tamper"}') } finally { $writer.Dispose() }
    } finally { $archive.Dispose() }
    $rejected = $false
    try { Add-AppxPackage -Path $tampered -ErrorAction Stop } catch { $rejected = $true }
    if (-not $rejected) { throw 'Windows accepted a tampered signed package.' }
    Remove-Item -LiteralPath $tampered -Force
    Add-AppxPackage -Path $PackagePath
    $installed = Get-AppxPackage -Name $identity
    if ($null -eq $installed) { throw 'Native package registration missing.' }
    foreach ($relative in @('Skillhold.Agent.exe', 'Skillhold.Tray.exe', 'version.json', 'native-package.json', 'release-public-key.pem', 'updater/Skillhold.Updater.exe')) {
        if (-not (Test-Path -LiteralPath (Join-Path $installed.InstallLocation $relative))) { throw "Missing installed $relative" }
    }
    & (Join-Path $PSScriptRoot 'test-activation.ps1') -Executable (Join-Path $installed.InstallLocation 'Skillhold.Tray.exe') -DisposableAccount -NotificationActivationClient $NotificationActivationClient
    # Same-version reinstall must be idempotent and preserve external state.
    try { Add-AppxPackage -Path $PackagePath } catch {
        Get-Process -Name 'Skillhold.*' -ErrorAction SilentlyContinue | Format-Table ProcessName, Id | Out-Host
        Get-AppxLog -ErrorAction Continue | Format-List Time, ID, Message | Out-Host
        throw
    }
    Remove-AppxPackage -Package $installed.PackageFullName
    if (([IO.File]::ReadAllBytes($marker) -join ',') -ne '0,1,127,255') { throw 'Uninstall modified external pending state.' }
} finally {
    Get-AppxPackage -Name $identity | Remove-AppxPackage
    Remove-Item -LiteralPath $sentinel -Recurse -Force
    if ($tampered -and (Test-Path -LiteralPath $tampered)) { Remove-Item -LiteralPath $tampered -Force }
}
Write-Host 'Native signature rejection, install, repeat install and external-state retention passed. Interactive pairing, notifications, session restart and update recovery require separate desktop acceptance.'
