# Optional empty Development server. Runs on host, never on the clean guest.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$DotnetPath,
    [ValidateRange(1024,65535)][int]$Port = 51660,
    [string]$ListenAddress = '127.0.0.1'
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
# Configuration endpoints can override --urls. Also exclude inherited real data/import settings.
foreach ($entry in Get-ChildItem Env:) {
    if ($entry.Name -match '^(?:(?:ASPNETCORE|DOTNET)_)?(?:Kestrel(?:__|:)|Authority(?:__|:)|Library(?:__|:)|DevelopmentPackages(?:__|:)|APPLICATIONNAME$)') {
        throw 'Inherited server configuration is present. Use a fresh host shell without server overrides.'
    }
}
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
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
$null = New-Item -ItemType Directory -Path $root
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
$settings = @{
    ASPNETCORE_ENVIRONMENT = 'Development'; DOTNET_ENVIRONMENT = 'Development'
    Authority__DatabasePath = (Join-Path $root 'authority.db')
    Authority__BootstrapSecret = [IO.File]::ReadAllText($secretPath)
    Authority__AllowInsecureCookies = 'true'; Library__StoreRoot = (Join-Path $root 'store')
    Library__CanonicalRoot = (Join-Path $root 'canonical')
    DevelopmentPackages__Root = (Join-Path $root 'no-packages')
    DevelopmentPackages__PublicKeyPath = (Join-Path $root 'no-release-key.pem')
    DevelopmentPackages__CurrentBuildPath = (Join-Path $root 'no-current-build.json')
    AllowedHosts = $ListenAddress
    Logging__LogLevel__Default = 'Warning'
}
$old = @{}
try {
    foreach ($key in $settings.Keys) { $old[$key] = [Environment]::GetEnvironmentVariable($key, 'Process'); [Environment]::SetEnvironmentVariable($key, $settings[$key], 'Process') }
    $url = 'http://{0}:{1}' -f $ListenAddress, $Port
    $manifest = @{ schemaVersion = 1; url = $url; root = $root; assemblySha256 = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash; createdUtc = [DateTime]::UtcNow.ToString('o'); environment = 'Development'; data = 'new-empty-isolated'; guestConnectivity = 'UNVERIFIED' }
    [IO.File]::WriteAllText((Join-Path $root 'server.json'), ($manifest | ConvertTo-Json))
    Write-Host "Empty synthetic server: $url"
    Write-Host "Private state: $root. Bootstrap secret stays in its local file; do not put it in evidence. Ctrl+C stops the server."
    Write-Host 'No enrollment or acceptance starts here. No firewall rule is added. Guest reachability requires a separate bounded probe.'
    Push-Location $repository
    $webRoot = Join-Path $repository 'apps/web/dist'
    $arguments = @($assembly, '--urls', $url, '--contentRoot', $root)
    if (Test-Path -LiteralPath (Join-Path $webRoot 'index.html')) { $arguments += @('--webroot', $webRoot) }
    try { & $DotnetPath @arguments } finally { Pop-Location }
} finally {
    foreach ($key in $old.Keys) { [Environment]::SetEnvironmentVariable($key, $old[$key], 'Process') }
}
