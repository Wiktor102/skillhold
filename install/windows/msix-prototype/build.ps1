param(
    [Parameter(Mandatory = $true)][string]$PayloadRoot,
    [Parameter(Mandatory = $true)][string]$OutputRoot,
    [Parameter(Mandatory = $true)][string]$MakeAppx,
    [string]$Publisher = 'CN=Skillhold development',
    [ValidatePattern('^\d+\.\d+\.\d+\.\d+$')][string]$PackageVersion = '1.7.0.1'
)
$ErrorActionPreference = 'Stop'
if ($env:OS -ne 'Windows_NT') { throw 'Build this prototype on Windows with the Windows SDK and .NET 10.0.112.' }
$payload = (Resolve-Path -LiteralPath $PayloadRoot).Path
$output = [IO.Path]::GetFullPath($OutputRoot)
if (Test-Path -LiteralPath $output) { throw 'Use a fresh disposable output directory.' }
if ([int]$PackageVersion.Split('.')[0] -lt 1) { throw 'MSIX requires a nonzero major version.' }
foreach ($part in $PackageVersion.Split('.')) {
    if ([int]$part -gt 65535) { throw 'Each package-version component must fit UInt16.' }
}
foreach ($entry in @('Skillhold.Agent.exe', 'Skillhold.Tray.exe')) {
    if (-not (Test-Path -LiteralPath (Join-Path $payload "bin\$entry") -PathType Leaf)) { throw "Missing bin\$entry" }
}
New-Item -ItemType Directory -Path $output | Out-Null
$layout = Join-Path $output 'layout'
New-Item -ItemType Directory -Path $layout | Out-Null
Copy-Item -Path (Join-Path $payload 'bin\*') -Destination $layout -Recurse
& dotnet publish (Join-Path $PSScriptRoot 'launcher\Prototype.AgentLauncher.csproj') -c Release -r win-x64 --self-contained true -o $layout
if ($LASTEXITCODE -ne 0) { throw 'Agent launcher publish failed.' }
[xml]$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'AppxManifest.xml') -Raw
$manifest.Package.Identity.Publisher = $Publisher
$manifest.Package.Identity.Version = $PackageVersion
$manifest.Save((Join-Path $layout 'AppxManifest.xml'))
Add-Type -AssemblyName System.Drawing
$assets = Join-Path $layout 'Assets'
New-Item -ItemType Directory -Path $assets -Force | Out-Null
$iconPath = Join-Path $PSScriptRoot '..\..\..\apps\tray-windows\Assets\skillhold.ico'
$icon = New-Object Drawing.Icon($iconPath)
try {
    foreach ($asset in @(@('StoreLogo', 50), @('Square44x44Logo', 44), @('Square150x150Logo', 150))) {
        $bitmap = New-Object Drawing.Bitmap([int]$asset[1], [int]$asset[1])
        $graphics = [Drawing.Graphics]::FromImage($bitmap)
        try {
            $graphics.Clear([Drawing.Color]::Transparent)
            $graphics.DrawIcon($icon, (New-Object Drawing.Rectangle(0, 0, [int]$asset[1], [int]$asset[1])))
            $bitmap.Save((Join-Path $assets ($asset[0] + '.png')), [Drawing.Imaging.ImageFormat]::Png)
        } finally { $graphics.Dispose(); $bitmap.Dispose() }
    }
} finally { $icon.Dispose() }
$package = Join-Path $output 'Skillhold.MsixPrototype.msix'
& $MakeAppx pack /d $layout /p $package /o
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx validation/packing failed.' }
Write-Output $package
