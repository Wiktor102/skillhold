# Optional empty disposable server. Runs on host, never on the clean guest.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$DotnetPath,
    [ValidateRange(1024,65535)][int]$Port = 51660,
    [string]$ListenAddress = '127.0.0.1',
    [ValidateSet('Development','Production')][string]$Environment = 'Development',
    [ValidateScript({ -not [double]::IsNaN($_) -and -not [double]::IsInfinity($_) -and $_ -gt 0 -and $_ -le 1440 })][double]$PairingMinutes = 10,
    [ValidateRange(1,1800)][int]$StopAfterSeconds,
    [string]$ManifestPath
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# These helpers are exercised by inert source fixtures, without executing the launcher.
function Get-PairingServerSettings($Root, $SecretPath, $Environment, [double]$PairingMinutes, $ListenAddress) {
    return @{
        ASPNETCORE_ENVIRONMENT = $Environment; DOTNET_ENVIRONMENT = $Environment
        Authority__DatabasePath = (Join-Path $Root 'authority.db')
        Authority__BootstrapSecret = [IO.File]::ReadAllText($SecretPath)
        Authority__PairingMinutes = $PairingMinutes.ToString('R', [Globalization.CultureInfo]::InvariantCulture)
        Authority__AllowInsecureCookies = ($Environment -eq 'Development').ToString().ToLowerInvariant()
        Library__StoreRoot = (Join-Path $Root 'store'); Library__CanonicalRoot = (Join-Path $Root 'canonical')
        DevelopmentPackages__Root = (Join-Path $Root 'no-packages')
        DevelopmentPackages__PublicKeyPath = (Join-Path $Root 'no-release-key.pem')
        DevelopmentPackages__CurrentBuildPath = (Join-Path $Root 'no-current-build.json')
        AllowedHosts = $ListenAddress; Logging__LogLevel__Default = 'Warning'
    }
}
function Assert-PairingDirectoryAncestors($Path) {
    $parent = [IO.Path]::GetFullPath($Path)
    while ($parent) {
        $item = $null
        try { $item = Get-Item -LiteralPath $parent -Force -ErrorAction Stop }
        catch [Management.Automation.ItemNotFoundException] { }
        if ($null -ne $item) {
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or -not $item.PSIsContainer) {
                throw 'Server artifact directories and ancestors must be ordinary directories, never reparse points.'
            }
        }
        $parent = [IO.Path]::GetDirectoryName($parent)
    }
}
function Resolve-PairingManifestPath($Repository, $Path) {
    $base = [IO.Path]::GetFullPath((Join-Path $Repository '.artifacts/windows-acceptance'))
    $full = [IO.Path]::GetFullPath($Path)
    # A direct new child file keeps discovery simple and excludes traversal into existing state.
    if ([IO.Path]::GetFileName($full).IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0 -or [IO.Path]::GetDirectoryName($full) -ine $base -or [IO.Path]::GetExtension($full) -ine '.json' -or (Test-Path -LiteralPath $full)) {
        throw 'ManifestPath must be a new JSON file directly beneath .artifacts/windows-acceptance.'
    }
    Assert-PairingDirectoryAncestors $base
    return $full
}
# Configuration endpoints can override --urls. Also exclude inherited real data/import settings.
foreach ($entry in Get-ChildItem Env:) {
    if ($entry.Name -match '^(?:(?:ASPNETCORE|DOTNET)_)?(?:Kestrel(?:__|:)|Authority(?:__|:)|Library(?:__|:)|DevelopmentPackages(?:__|:)|APPLICATIONNAME$)') {
        throw 'Inherited server configuration is present. Use a fresh host shell without server overrides.'
    }
}
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
if ($ManifestPath) { $ManifestPath = Resolve-PairingManifestPath $repository $ManifestPath }
$assembly = Join-Path $repository 'apps/server/bin/Release/net10.0/Skillhold.Server.dll'
if (-not (Test-Path -LiteralPath $assembly -PathType Leaf)) { throw 'Build the server separately on the host first. No build runs in this script.' }
$DotnetPath = (Resolve-Path -LiteralPath $DotnetPath).Path
if ((& $DotnetPath --version) -ne '10.0.112') { throw 'Use the repository-pinned host .NET SDK 10.0.112.' }
if ($ListenAddress -ne '127.0.0.1') {
    $address = @(Get-NetIPAddress -AddressFamily IPv4 | Where-Object { $_.IPAddress -eq $ListenAddress -and $_.InterfaceAlias -like 'vEthernet*' })
    if ($address.Count -ne 1) { throw 'Only loopback or a local Hyper-V virtual adapter IPv4 address is allowed.' }
}
if (Get-NetTCPConnection -State Listen -LocalPort $Port -ErrorAction SilentlyContinue) { throw 'Port is already in use. Existing listeners are never stopped.' }
$root = Join-Path $repository ('.artifacts/windows-acceptance/servers/' + [guid]::NewGuid().ToString('D'))
Assert-PairingDirectoryAncestors $root
$null = New-Item -ItemType Directory -Path $root
Assert-PairingDirectoryAncestors $root
# Restrict only this new private artifact directory. No host policy/trust changes.
$acl = New-Object Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
foreach ($sid in @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value, 'S-1-5-32-544', 'S-1-5-18')) {
    $acl.AddAccessRule((New-Object Security.AccessControl.FileSystemAccessRule([Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')))
}
Set-Acl -LiteralPath $root -AclObject $acl
$random = New-Object byte[] 32
$generator = [Security.Cryptography.RandomNumberGenerator]::Create()
try { $generator.GetBytes($random) } finally { $generator.Dispose() }
$secretPath = Join-Path $root 'bootstrap-secret'
[IO.File]::WriteAllText($secretPath, [Convert]::ToBase64String($random))
$settings = Get-PairingServerSettings $root $secretPath $Environment $PairingMinutes $ListenAddress
$url = 'http://{0}:{1}' -f $ListenAddress, $Port
$manifest = [ordered]@{
    schemaVersion = 2; url = $url; root = $root
    assemblySha256 = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash
    createdUtc = [DateTime]::UtcNow.ToString('o'); environment = $Environment
    pairingMinutes = $PairingMinutes; stopAfterSeconds = $(if ($StopAfterSeconds) { $StopAfterSeconds } else { $null })
    wrapperPid = $PID; childPid = $null; childStartedUtc = $null
    status = 'starting'; stoppedUtc = $null; exitCode = $null
    data = 'new-empty-isolated'; guestConnectivity = 'UNVERIFIED'
}
# Reserve the caller's discovery file without ever overwriting an existing file.
$report = $null
$child = $null
try {
    if ($ManifestPath) { $report = [IO.File]::Open($ManifestPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::Read) }
    function Save-ServerManifest {
        $json = $manifest | ConvertTo-Json
        [IO.File]::WriteAllText((Join-Path $root 'server.json'), $json)
        if ($null -ne $report) {
            $bytes = [Text.Encoding]::UTF8.GetBytes($json)
            $report.Position = 0; $report.SetLength(0); $report.Write($bytes, 0, $bytes.Length); $report.Flush()
        }
    }
    Save-ServerManifest
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $DotnetPath
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.WorkingDirectory = $repository
    # All arguments are controlled paths/URL, never secret material. Quote Windows paths.
    $arguments = @($assembly, '--urls', $url, '--contentRoot', $root)
    $webRoot = Join-Path $repository 'apps/web/dist'
    if (Test-Path -LiteralPath (Join-Path $webRoot 'index.html')) { $arguments += @('--webroot', $webRoot) }
    $start.Arguments = ($arguments | ForEach-Object { '"' + $_ + '"' }) -join ' '
    foreach ($key in $settings.Keys) { $start.EnvironmentVariables[$key] = $settings[$key] }
    $child = New-Object Diagnostics.Process
    $child.StartInfo = $start
    if (-not $child.Start()) { throw 'Isolated server child did not start.' }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $manifest.childPid = $child.Id
    $manifest.childStartedUtc = $child.StartTime.ToUniversalTime().ToString('o')
    $manifest.status = 'running'
    Save-ServerManifest
    Write-Host "Empty synthetic server: $url"
    Write-Host "Private state: $root. Bootstrap secret stays in its local file; do not put it in evidence. Ctrl+C stops the server."
    Write-Host 'No enrollment or acceptance starts here. No firewall rule is added. Guest reachability requires a separate bounded probe.'
    while (-not $child.WaitForExit(200)) {
        if ($StopAfterSeconds -and $clock.Elapsed.TotalSeconds -ge $StopAfterSeconds) {
            $manifest.status = 'deadline-reached'
            # The retained Process object owns this exact child handle. Never search by port/name/PID.
            $child.Kill()
            break
        }
    }
} finally {
    try {
        if ($null -ne $child -and $manifest.childPid) {
            if (-not $child.HasExited) { $child.Kill() }
            if ($child.WaitForExit(5000)) { $manifest.exitCode = $child.ExitCode }
            if ($manifest.status -eq 'running') { $manifest.status = 'stopped' }
        } elseif ($manifest.status -eq 'starting') { $manifest.status = 'launch-failed' }
        $manifest.stoppedUtc = [DateTime]::UtcNow.ToString('o')
        if (Test-Path Function:Save-ServerManifest) { Save-ServerManifest }
    } finally {
        if ($null -ne $report) { $report.Dispose() }
        if ($null -ne $child) { $child.Dispose() }
        $settings.Clear()
    }
}
