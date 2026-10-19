param(
    [Parameter(Mandatory=$true)][ValidateSet('inspect','deploy','start')][string]$Action,
    [Parameter(Mandatory=$true)][string]$PackageName,
    [Parameter(Mandatory=$true)][string]$Publisher,
    [string]$Archive,
    [string]$ConfigRoot,
    [string]$DataRoot
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if ($PackageName -notin @('Skillhold', 'Skillhold.Development')) { throw 'Unsupported package identity.' }
function Get-OwnedPackage {
    $packages = @(Get-AppxPackage -Name $PackageName | Where-Object { $_.Name -eq $PackageName })
    if ($packages.Count -ne 1 -or $packages[0].Publisher -cne $Publisher -or $packages[0].Architecture -ne 'X64') {
        throw 'The current-user package identity differs from this installation.'
    }
    return $packages[0]
}
$package = Get-OwnedPackage
if ($Action -eq 'deploy') {
    if (-not [IO.Path]::IsPathRooted($Archive) -or [IO.Path]::GetExtension($Archive) -ne '.msix') { throw 'A verified local MSIX is required.' }
    # Windows verifies the platform signature and prevents a publisher/identity change.
    # Never allow downgrade or disable signature validation.
    Add-AppxPackage -Path $Archive -ForceTargetApplicationShutdown -ErrorAction Stop | Out-Null
    $package = Get-OwnedPackage
}
if ($Action -eq 'start') {
    if (-not [IO.Path]::IsPathRooted($ConfigRoot) -or -not [IO.Path]::IsPathRooted($DataRoot) -or $ConfigRoot.Contains('"') -or $DataRoot.Contains('"')) { throw 'Invalid companion paths.' }
    $arguments = 'run --config-root "{0}" --data-root "{1}"' -f $ConfigRoot.TrimEnd('\'), $DataRoot.TrimEnd('\')
    Start-Process -FilePath (Join-Path $package.InstallLocation 'Skillhold.Agent.exe') -ArgumentList $arguments -WindowStyle Hidden
    $explorer = Join-Path ([Environment]::GetFolderPath('Windows')) 'explorer.exe'
    Start-Process -FilePath $explorer -ArgumentList ('shell:AppsFolder\' + $package.PackageFamilyName + '!Skillhold')
}
$metadata = Get-Content -LiteralPath (Join-Path $package.InstallLocation 'version.json') -Raw | ConvertFrom-Json
@{ version=$metadata.version; installRoot=$package.InstallLocation; numericVersion=$package.Version.ToString() } | ConvertTo-Json -Compress
