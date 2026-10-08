[CmdletBinding()]
param(
    [ValidateSet('Install', 'Repair', 'Uninstall', 'Status')]
    [string]$Operation = 'Install',
    [string]$Origin = $env:SKILLHOLD_RELEASE_ORIGIN,
    [string]$Server = '',
    [string]$Version = '',
    [string]$InstallRoot = '',
    [string]$DataRoot = '',
    [string]$PublicKeyPath = '',
    [switch]$AllowDevelopment,
    [switch]$KeepOwnedLinks,
    [switch]$NoStart
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$embeddedPublicKey = @'
__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__
'@

. (Join-Path $PSScriptRoot 'windows\WindowsLifecycle.ps1')

function Assert-SkillholdPowerShell {
    if ($PSVersionTable.PSVersion -lt [version]'7.4.0') {
        throw 'Skillhold Windows installation requires PowerShell 7.4 or later so RSA-PSS manifest verification is available. Install the current PowerShell 7 release and run this script again.'
    }
    if (-not [Environment]::Is64BitOperatingSystem) {
        throw 'Skillhold Windows releases currently support x64 Windows only.'
    }
}

function Get-SkillholdPublicKey {
    if ($AllowDevelopment -and [string]::IsNullOrWhiteSpace($PublicKeyPath)) {
        throw 'Development manifests require an explicit local public key path.'
    }
    if (-not [string]::IsNullOrWhiteSpace($PublicKeyPath)) {
        if (-not $AllowDevelopment) {
            throw 'An external public key is accepted only with -AllowDevelopment for an explicit local test installation.'
        }
        if (-not (Test-Path -LiteralPath $PublicKeyPath -PathType Leaf)) {
            throw "The development public key was not found: $PublicKeyPath"
        }
        return Get-Content -LiteralPath $PublicKeyPath -Raw
    }

    if (-not $embeddedPublicKey.TrimStart().StartsWith('-----BEGIN PUBLIC KEY-----', [StringComparison]::Ordinal)) {
        throw 'This installer has no embedded production release public key. Obtain the hosted production installer after the release trust key is configured.'
    }
    return $embeddedPublicKey
}

function Get-SkillholdHttpsOrigin {
    if ([string]::IsNullOrWhiteSpace($Origin)) {
        throw 'A trusted HTTPS release origin is required. Pass -Origin or set SKILLHOLD_RELEASE_ORIGIN.'
    }
    $originUri = $null
    if (-not [Uri]::TryCreate($Origin, [UriKind]::Absolute, [ref]$originUri) -or
        -not [string]::Equals($originUri.Scheme, 'https', [StringComparison]::OrdinalIgnoreCase) -or
        $originUri.UserInfo.Length -ne 0 -or
        $originUri.Query.Length -ne 0 -or
        $originUri.Fragment.Length -ne 0) {
        throw 'The release origin must be an HTTPS URL without embedded credentials, query parameters or fragments.'
    }
    return $originUri.AbsoluteUri.TrimEnd('/')
}

function Get-SkillholdHttpsServer {
    if ([string]::IsNullOrWhiteSpace($Server)) {
        return $null
    }

    $serverUri = $null
    if (-not [Uri]::TryCreate($Server, [UriKind]::Absolute, [ref]$serverUri) -or
        -not [string]::Equals($serverUri.Scheme, 'https', [StringComparison]::OrdinalIgnoreCase) -or
        $serverUri.UserInfo.Length -ne 0 -or
        $serverUri.Query.Length -ne 0 -or
        $serverUri.Fragment.Length -ne 0) {
        throw 'The server URL must be an HTTPS URL without embedded credentials, query parameters or fragments.'
    }
    return $serverUri.AbsoluteUri.TrimEnd('/')
}

function Get-SkillholdReleaseUrl {
    param(
        [Parameter(Mandatory = $true)]
        [string]$BaseOrigin,
        [string]$RequestedVersion = ''
    )

    if (-not [string]::IsNullOrWhiteSpace($RequestedVersion) -and
        $RequestedVersion -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$') {
        throw 'Version must use the signed release version format.'
    }
    if ([string]::IsNullOrWhiteSpace($RequestedVersion)) {
        return "$BaseOrigin/release.json"
    }
    return "$BaseOrigin/$RequestedVersion/release.json"
}

function Get-SkillholdArtifactUrl {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ManifestUri,
        [Parameter(Mandatory = $true)]
        [string]$FileName
    )

    $base = $null
    if (-not [Uri]::TryCreate($ManifestUri, [UriKind]::Absolute, [ref]$base) -or
        -not [string]::Equals($base.Scheme, 'https', [StringComparison]::OrdinalIgnoreCase) -or
        $base.UserInfo.Length -ne 0 -or $base.Query.Length -ne 0 -or $base.Fragment.Length -ne 0 -or
        -not $base.AbsolutePath.EndsWith('/release.json', [StringComparison]::OrdinalIgnoreCase) -or
        $FileName -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,180}$' -or $FileName.Contains('..')) {
        throw 'The release manifest or artifact URL is invalid.'
    }
    return ([Uri]::new($base, $FileName)).AbsoluteUri
}

function Invoke-SkillholdDownload {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Uri,
        [Parameter(Mandatory = $true)]
        [string]$Destination,
        [int64]$MaximumBytes = 2GB
    )

    $parsed = [Uri]$Uri
    if (-not [string]::Equals($parsed.Scheme, 'https', [StringComparison]::OrdinalIgnoreCase) -or
        $parsed.UserInfo.Length -ne 0 -or
        $parsed.Query.Length -ne 0 -or
        $parsed.Fragment.Length -ne 0) {
        throw 'Release downloads must use HTTPS without credentials, query parameters or fragments.'
    }
    $handler = [Net.Http.HttpClientHandler]::new()
    $handler.AllowAutoRedirect = $false
    $client = [Net.Http.HttpClient]::new($handler)
    $client.Timeout = [TimeSpan]::FromSeconds(30)
    # ResponseHeadersRead makes HttpClient.Timeout cover only the headers. Keep a
    # separate whole-transfer deadline so a server that stalls the body cannot
    # leave the installer blocked indefinitely.
    $transferTimeout = [Threading.CancellationTokenSource]::new()
    $transferTimeout.CancelAfter([TimeSpan]::FromSeconds(120))
    $response = $null
    $inputStream = $null
    $outputStream = $null
    try {
        $response = $client.GetAsync($parsed, [Net.Http.HttpCompletionOption]::ResponseHeadersRead, $transferTimeout.Token).GetAwaiter().GetResult()
        if (-not $response.IsSuccessStatusCode) {
            throw "Release download returned HTTP $([int]$response.StatusCode)."
        }
        if ($response.Content.Headers.ContentLength -gt $MaximumBytes) {
            throw 'Release download exceeds the permitted size bound.'
        }
        $inputStream = $response.Content.ReadAsStreamAsync($transferTimeout.Token).GetAwaiter().GetResult()
        $outputStream = [IO.File]::Open($Destination, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
        $buffer = [byte[]]::new(81920)
        [int64]$total = 0
        while (($read = $inputStream.ReadAsync($buffer, 0, $buffer.Length, $transferTimeout.Token).GetAwaiter().GetResult()) -gt 0) {
            $total += $read
            if ($total -gt $MaximumBytes) {
                throw 'Release download exceeds the permitted size bound.'
            }
            $outputStream.Write($buffer, 0, $read)
        }
    }
    catch {
        if (Test-Path -LiteralPath $Destination) {
            Remove-Item -LiteralPath $Destination -Force -ErrorAction SilentlyContinue
        }
        throw
    }
    finally {
        $outputStream?.Dispose()
        $inputStream?.Dispose()
        $response?.Dispose()
        $transferTimeout.Dispose()
        $client.Dispose()
        $handler.Dispose()
    }
}

function Assert-SkillholdManifest {
    param(
        [Parameter(Mandatory = $true)]
        [byte[]]$ManifestBytes,
        [Parameter(Mandatory = $true)]
        [string]$SignatureText,
        [Parameter(Mandatory = $true)]
        [string]$PublicKey,
        [switch]$AllowDevelopmentManifest
    )

    if ($ManifestBytes.Length -eq 0 -or $ManifestBytes.Length -gt 65536) {
        throw 'The signed release manifest is empty or too large.'
    }
    if (-not $PublicKey.Contains('BEGIN PUBLIC KEY')) {
        throw 'The pinned release key is not a SubjectPublicKeyInfo PEM.'
    }
    $rsa = [Security.Cryptography.RSA]::Create()
    try {
        try {
            $rsa.ImportFromPem($PublicKey)
        }
        catch {
            throw 'The pinned release public key is invalid.'
        }
        if ($rsa.KeySize -lt 3072) {
            throw 'The pinned release public key must be RSA 3072 bits or stronger.'
        }

        try {
            $signature = [Convert]::FromBase64String($SignatureText.Trim())
        }
        catch {
            throw 'The release signature is not valid base64.'
        }
        if (-not $rsa.VerifyData(
                $ManifestBytes,
                $signature,
                [Security.Cryptography.HashAlgorithmName]::SHA256,
                [Security.Cryptography.RSASignaturePadding]::Pss)) {
            throw 'Release signature verification failed.'
        }
    }
    finally {
        $rsa.Dispose()
    }

    try {
        $utf8 = [Text.UTF8Encoding]::new($false, $true)
        $manifest = $utf8.GetString($ManifestBytes) | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        throw 'The signed release manifest is not valid UTF-8 JSON.'
    }
    $publishedAt = [DateTimeOffset]::MinValue
    $publishedAtValid = $null -ne $manifest.publishedAt -and
        [DateTimeOffset]::TryParse(
            [string]$manifest.publishedAt,
            [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::RoundtripKind,
            [ref]$publishedAt)
    $unknownManifestProperties = @($manifest.PSObject.Properties.Name | Where-Object {
        $_ -notin @('schemaVersion', 'version', 'publishedAt', 'protocol', 'artifacts', 'trust')
    })
    if ($null -eq $manifest.schemaVersion -or [int]$manifest.schemaVersion -ne 1 -or
        [string]::IsNullOrWhiteSpace([string]$manifest.version) -or
        [string]$manifest.version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$' -or
        $null -eq $manifest.protocol -or [int]$manifest.protocol.minimum -lt 1 -or
        [int]$manifest.protocol.maximum -lt [int]$manifest.protocol.minimum -or
        [int]$manifest.protocol.minimum -gt 1 -or [int]$manifest.protocol.maximum -lt 1 -or
        -not $publishedAtValid -or $publishedAt -eq [DateTimeOffset]::MinValue -or
        $unknownManifestProperties.Count -ne 0) {
        throw 'The signed release manifest has unsupported metadata.'
    }
    $unknownProtocolProperties = @($manifest.protocol.PSObject.Properties.Name | Where-Object {
        $_ -notin @('minimum', 'maximum')
    })
    if ($unknownProtocolProperties.Count -ne 0) {
        throw 'The signed release manifest has unsupported protocol metadata.'
    }
    $trust = [string]$manifest.trust
    if ([string]::IsNullOrWhiteSpace($trust)) {
        throw 'The signed release manifest must declare trust as production or development.'
    }
    if ($trust -eq 'development' -and -not $AllowDevelopmentManifest) {
        throw 'Development release manifests require -AllowDevelopment and an explicit local public key.'
    }
    if ($trust -ne 'production' -and $trust -ne 'development') {
        throw 'The release trust mode is unsupported.'
    }
    $artifactList = @($manifest.artifacts)
    if ($null -eq $manifest.artifacts -or $artifactList.Count -eq 0 -or $artifactList.Count -gt 8) {
        throw 'The signed release manifest contains no artifacts.'
    }
    $identities = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    $fileNames = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($artifact in $artifactList) {
        $component = [string]$artifact.component
        $platform = [string]$artifact.platform
        $architecture = [string]$artifact.architecture
        $fileName = [string]$artifact.fileName
        $artifactProperties = @($artifact.PSObject.Properties.Name | Where-Object {
            $_ -notin @('component', 'platform', 'architecture', 'fileName', 'sha256', 'sizeBytes')
        })
        $expectedSuffix = if ($platform -eq 'linux') { '.tar.gz' } else { '.zip' }
        if ($component -notin @('client', 'server') -or
            $platform -notin @('windows', 'linux') -or
            ($component -eq 'server' -and $platform -ne 'linux') -or
            $architecture -ne 'x64' -or
            $fileName -notmatch '^[A-Za-z0-9][A-Za-z0-9._-]{0,180}$' -or
            $fileName.Contains('..') -or
            -not $fileName.EndsWith($expectedSuffix, [StringComparison]::Ordinal) -or
            $artifactProperties.Count -ne 0 -or
            [string]$artifact.sha256 -notmatch '^[a-f0-9]{64}$' -or
            [int64]$artifact.sizeBytes -le 0 -or
            [int64]$artifact.sizeBytes -gt 1073741824 -or
            -not $identities.Add("$component/$platform/$architecture") -or
            -not $fileNames.Add($fileName)) {
            throw 'The signed release manifest contains an unsafe artifact.'
        }
    }
    return $manifest
}

function Get-SkillholdWindowsArtifact {
    param(
        [Parameter(Mandatory = $true)]
        [object]$Manifest
    )

    $matches = @($Manifest.artifacts | Where-Object {
        [string]$_.component -eq 'client' -and
        [string]$_.platform -eq 'windows' -and
        [string]$_.architecture -eq 'x64'
    })
    if ($matches.Count -ne 1) {
        throw 'The release has no unique Windows x64 client artifact.'
    }
    return $matches[0]
}

function Assert-SkillholdArtifact {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,
        [Parameter(Mandatory = $true)]
        [object]$Artifact
    )

    $info = Get-Item -LiteralPath $Path -ErrorAction Stop
    if ([int64]$info.Length -ne [int64]$Artifact.sizeBytes) {
        throw 'The downloaded artifact size does not match the signed manifest.'
    }
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
    if (-not [string]::Equals($actual, [string]$Artifact.sha256, [StringComparison]::Ordinal)) {
        throw 'The downloaded artifact hash does not match the signed manifest.'
    }
}

function Assert-SkillholdZipEntryName {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Name
    )

    $normalized = $Name.TrimEnd('\')
    if ([string]::IsNullOrWhiteSpace($normalized)) {
        throw 'The release ZIP contains an empty path.'
    }
    if ([IO.Path]::IsPathRooted($normalized) -or
        $normalized -match '(^|\\)\.\.(\\|$)' -or
        $normalized -match '\\\\' -or
        $normalized.Contains(':') -or
        $normalized.IndexOfAny([char[]](0..31)) -ge 0) {
        throw 'The release ZIP contains an unsafe path.'
    }

    foreach ($segment in $normalized.Split('\', [StringSplitOptions]::RemoveEmptyEntries)) {
        if ($segment -eq '.') {
            throw 'The release ZIP contains a non-canonical path segment.'
        }
        if ($segment.EndsWith(' ', [StringComparison]::Ordinal) -or
            $segment.EndsWith('.', [StringComparison]::Ordinal)) {
            throw 'The release ZIP contains a Windows path segment with a trailing dot or space.'
        }
        $stem = $segment.Split('.')[0].ToUpperInvariant()
        if ($stem -match '^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])$') {
            throw 'The release ZIP contains a Windows reserved device name.'
        }
    }
}

function Test-SkillholdZipEntrySymlink {
    param([Parameter(Mandatory = $true)][IO.Compression.ZipArchiveEntry]$Entry)

    # ZIP writers encode Unix file mode in the high word and DOS attributes in
    # the low word. Reject both symbolic links and reparse-point attributes;
    # extraction must never create a path whose target is outside the package.
    $unixType = ($Entry.ExternalAttributes -shr 16) -band 0xF000
    return $unixType -eq 0xA000 -or ($Entry.ExternalAttributes -band 0x400) -ne 0
}

function Expand-SkillholdWindowsArtifact {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ArchivePath,
        [Parameter(Mandatory = $true)]
        [string]$Destination
    )

    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($ArchivePath)
    try {
        $foundAgent = $false
        $foundTray = $false
        $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $entryCount = 0
        [int64]$totalExpandedBytes = 0
        $maximumEntries = 10000
        [int64]$maximumEntryBytes = 512MB
        [int64]$maximumExpandedBytes = 1GB
        foreach ($entry in $archive.Entries) {
            $entryCount++
            if ($entryCount -gt $maximumEntries) {
                throw 'The release ZIP contains too many entries.'
            }
            $name = $entry.FullName.Replace('/', [char]92)
            Assert-SkillholdZipEntryName -Name $name
            $normalized = $name.TrimEnd([char]92)
            if (-not $seen.Add($normalized)) {
                throw 'The release ZIP contains duplicate paths (case-insensitive Windows comparison).'
            }
            if (Test-SkillholdZipEntrySymlink -Entry $entry) {
                throw 'The release ZIP contains a symbolic link or reparse-point entry.'
            }
            if ($entry.Length -lt 0 -or $entry.Length -gt $maximumEntryBytes) {
                throw 'The release ZIP contains an entry larger than the permitted extraction bound.'
            }
            if ($maximumExpandedBytes - $totalExpandedBytes -lt $entry.Length) {
                throw 'The release ZIP exceeds the permitted total extraction bound.'
            }
            $totalExpandedBytes += [int64]$entry.Length
            if (-not $entry.FullName.EndsWith('/')) {
                if ($normalized -ceq ('bin' + [char]92 + 'Skillhold.Agent.exe')) { $foundAgent = $true }
                if ($normalized -ceq ('bin' + [char]92 + 'Skillhold.Tray.exe') -or
                    $normalized -ceq ('bin' + [char]92 + 'tray' + [char]92 + 'Skillhold.Tray.exe')) { $foundTray = $true }
            }
        }
        if (-not $foundAgent -or -not $foundTray) {
            throw 'The release ZIP does not contain the expected agent and tray binaries.'
        }
        [IO.Compression.ZipFile]::ExtractToDirectory($ArchivePath, $Destination)
    }
    finally {
        $archive.Dispose()
    }
}

function Test-SkillholdExtractedTreeMatches {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ExpectedRoot,
        [Parameter(Mandatory = $true)]
        [string]$ActualRoot
    )

    $expectedRootItem = Get-Item -LiteralPath $ExpectedRoot -Force -ErrorAction Stop
    $actualRootItem = Get-Item -LiteralPath $ActualRoot -Force -ErrorAction Stop
    if (($expectedRootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0 -or
        ($actualRootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'The release root or existing version root is a reparse point; refusing to trust it.'
    }
    $expectedFiles = @{}
    foreach ($item in @(Get-ChildItem -LiteralPath $ExpectedRoot -Recurse -Force)) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw 'The staged release contains a reparse point.'
        }
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $ExpectedRoot -File -Recurse -Force)) {
        $relative = [IO.Path]::GetRelativePath($ExpectedRoot, $file.FullName)
        $expectedFiles[$relative] = $file
    }
    $actualFiles = @{}
    foreach ($item in @(Get-ChildItem -LiteralPath $ActualRoot -Recurse -Force)) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw 'The existing version contains a reparse point; refusing to trust it.'
        }
    }
    foreach ($file in @(Get-ChildItem -LiteralPath $ActualRoot -File -Recurse -Force)) {
        $relative = [IO.Path]::GetRelativePath($ActualRoot, $file.FullName)
        if ($relative -eq '.skillhold-artifact-sha256' -or $relative -eq '.skillhold-release-files.json') {
            continue
        }
        $actualFiles[$relative] = $file
    }
    if ($expectedFiles.Count -ne $actualFiles.Count) {
        return $false
    }
    foreach ($relative in $expectedFiles.Keys) {
        if (-not $actualFiles.ContainsKey($relative)) {
            return $false
        }
        $expectedHash = (Get-FileHash -LiteralPath $expectedFiles[$relative].FullName -Algorithm SHA256).Hash
        $actualHash = (Get-FileHash -LiteralPath $actualFiles[$relative].FullName -Algorithm SHA256).Hash
        if (-not [string]::Equals($expectedHash, $actualHash, [StringComparison]::OrdinalIgnoreCase)) {
            return $false
        }
    }
    return $true
}

function Install-SkillholdWindowsClient {
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths,
        [Parameter(Mandatory = $true)]
        [string]$BaseOrigin,
        [string]$PairServer,
        [switch]$AllowDevelopmentManifest
    )

    Assert-SkillholdInstallRootOwnership -Paths $Paths
    $publicKey = Get-SkillholdPublicKey
    $temporaryRoot = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-install-' + [Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $temporaryRoot -Force | Out-Null
    try {
        $manifestPath = Join-Path $temporaryRoot 'release.json'
        $signaturePath = Join-Path $temporaryRoot 'release.sig'
        $manifestUri = Get-SkillholdReleaseUrl -BaseOrigin $BaseOrigin -RequestedVersion $Version
        Invoke-SkillholdDownload -Uri $manifestUri -Destination $manifestPath -MaximumBytes 65536
        Invoke-SkillholdDownload -Uri ($manifestUri -replace '/release\.json$', '/release.sig') -Destination $signaturePath -MaximumBytes 65536
        $manifestBytes = [IO.File]::ReadAllBytes($manifestPath)
        $verification = @{
            ManifestBytes = $manifestBytes
            SignatureText = [IO.File]::ReadAllText($signaturePath)
            PublicKey = $publicKey
            AllowDevelopmentManifest = $AllowDevelopmentManifest
        }
        $manifest = Assert-SkillholdManifest @verification
        if (-not [string]::IsNullOrWhiteSpace($Version) -and [string]$manifest.version -ne $Version) {
            throw 'The signed release version does not match the requested version.'
        }
        $artifact = Get-SkillholdWindowsArtifact -Manifest $manifest
        $archivePath = Join-Path $temporaryRoot ([IO.Path]::GetFileName([string]$artifact.fileName))
        $artifactUri = Get-SkillholdArtifactUrl -ManifestUri $manifestUri -FileName ([string]$artifact.fileName)
        Invoke-SkillholdDownload -Uri $artifactUri -Destination $archivePath -MaximumBytes ([int64]$artifact.sizeBytes)
        Assert-SkillholdArtifact -Path $archivePath -Artifact $artifact

        $existing = Get-SkillholdCurrentVersion -Paths $Paths
        if ($null -ne $existing -and $existing -ne [string]$manifest.version) {
            throw "The installed version is $existing, but the requested release is $($manifest.version). The Stage 07 updater must perform version changes."
        }
        New-Item -ItemType Directory -Path $Paths.DataRoot -Force | Out-Null
        New-Item -ItemType Directory -Path $Paths.InstallRoot -Force | Out-Null
        Protect-SkillholdDirectory -Path $Paths.DataRoot
        Protect-SkillholdDirectory -Path $Paths.InstallRoot
        if (Test-Path -LiteralPath $Paths.VersionsRoot -Force) {
            $versionsItem = Get-Item -LiteralPath $Paths.VersionsRoot -Force -ErrorAction Stop
            if (($versionsItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw 'The versions directory is a reparse point; refusing to install outside the Skillhold root.'
            }
        }
        foreach ($ownedFile in @($Paths.CurrentVersionPath, $Paths.InstallMarkerPath)) {
            if (Test-Path -LiteralPath $ownedFile -Force) {
                $ownedItem = Get-Item -LiteralPath $ownedFile -Force -ErrorAction Stop
                if (($ownedItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                    throw "Skillhold ownership file is a reparse point: $ownedFile"
                }
            }
        }
        $versionRoot = Join-Path $Paths.VersionsRoot ([string]$manifest.version)
        if (Test-Path -LiteralPath $versionRoot -Force) {
            $versionItem = Get-Item -LiteralPath $versionRoot -Force -ErrorAction Stop
            if (($versionItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw 'The installed version directory is a reparse point; refusing to modify it.'
            }
        }
        $agentPath = Join-Path $versionRoot 'bin\Skillhold.Agent.exe'
        $versionMarkerPath = Join-Path $versionRoot '.skillhold-artifact-sha256'
        $staging = "$versionRoot.tmp-$([Guid]::NewGuid().ToString('N'))"
        New-Item -ItemType Directory -Path $staging -Force | Out-Null
        try {
            Expand-SkillholdWindowsArtifact -ArchivePath $archivePath -Destination $staging
            if (Test-Path -LiteralPath $versionRoot) {
                $existingChildren = @(Get-ChildItem -LiteralPath $versionRoot -Force)
                if ($existingChildren.Count -eq 0) {
                    Remove-Item -LiteralPath $versionRoot -Force
                    New-Item -ItemType Directory -Path $Paths.VersionsRoot -Force | Out-Null
                    Move-Item -LiteralPath $staging -Destination $versionRoot
                }
                else {
                    if (-not (Test-Path -LiteralPath $versionMarkerPath -PathType Leaf)) {
                        throw "The existing version directory $([string]$manifest.version) is non-empty and has no release hash marker. Refusing to overwrite it."
                    }
                    $storedArtifactHash = (Get-Content -LiteralPath $versionMarkerPath -Raw -ErrorAction Stop).Trim()
                    if (-not [string]::Equals($storedArtifactHash, [string]$artifact.sha256, [StringComparison]::OrdinalIgnoreCase)) {
                        throw "The existing version directory $([string]$manifest.version) does not match the signed release artifact."
                    }
                    if (-not (Test-SkillholdExtractedTreeMatches -ExpectedRoot $staging -ActualRoot $versionRoot)) {
                        throw "The existing version directory $([string]$manifest.version) has changed release files. Refusing to trust it."
                    }
                }
            }
            else {
                New-Item -ItemType Directory -Path $Paths.VersionsRoot -Force | Out-Null
                Move-Item -LiteralPath $staging -Destination $versionRoot
            }
        [IO.File]::WriteAllText(
            $versionMarkerPath,
            ([string]$artifact.sha256).ToLowerInvariant() + [Environment]::NewLine,
            [Text.UTF8Encoding]::new($false))
        Write-SkillholdReleaseFileTree -Root $versionRoot -ArtifactSha256 ([string]$artifact.sha256)
        }
        finally {
            if (Test-Path -LiteralPath $staging) {
                Remove-Item -LiteralPath $staging -Recurse -Force
            }
        }
        [IO.File]::WriteAllText($Paths.InstallMarkerPath, 'Skillhold per-user application root v1' + [Environment]::NewLine)
        Set-SkillholdCurrentVersion -Paths $Paths -Version ([string]$manifest.version)
        if (-not (Test-Path -LiteralPath (Join-Path $Paths.ConfigRoot 'device.json') -PathType Leaf) -and
            -not [string]::IsNullOrWhiteSpace($PairServer)) {
            Write-Output 'Pairing this computer. Approve the displayed code in the Skillhold dashboard.'
            & $agentPath pair --server $PairServer --config-root $Paths.ConfigRoot --data-root $Paths.DataRoot
            if ($LASTEXITCODE -ne 0) {
                throw "Pairing failed with exit code $LASTEXITCODE. Background tasks were not started."
            }
        }
        $updaterSource = Join-Path $versionRoot 'bin\updater'
        if (Test-Path -LiteralPath (Join-Path $updaterSource 'Skillhold.Updater.exe') -PathType Leaf) {
            $stableUpdater = Join-Path $Paths.InstallRoot 'updater'
            Protect-SkillholdDirectory -Path $stableUpdater
            $updateJournalPath = Join-Path $Paths.StateRoot 'update-journal.json'
            if (Test-Path -LiteralPath $updateJournalPath -PathType Leaf) {
                $pendingUpdate = Get-Content -LiteralPath $updateJournalPath -Raw | ConvertFrom-Json
                if ($pendingUpdate.state -notin @('healthy', 'failed', 'rolled-back')) {
                    throw 'An update is pending. Resume the update before reinstalling its helper.'
                }
            }
            Copy-Item -Path (Join-Path $updaterSource '*') -Destination $stableUpdater -Recurse -Force
            [IO.File]::WriteAllText((Join-Path $Paths.ConfigRoot 'release-public-key.pem'), $publicKey)
            $updateConfig = [ordered]@{
                installRoot = $Paths.InstallRoot; configRoot = $Paths.ConfigRoot; dataRoot = $Paths.DataRoot
                stateRoot = $Paths.StateRoot; releaseOrigin = $Origin.TrimEnd('/'); currentVersion = [string]$manifest.version
                publicKeyPath = Join-Path $Paths.ConfigRoot 'release-public-key.pem'
                helperPath = Join-Path $stableUpdater 'Skillhold.Updater.exe'
                lifecycle = 'task-scheduler'; fixtureMode = $false; healthTimeoutSeconds = 60
            }
            [IO.File]::WriteAllText((Join-Path $Paths.ConfigRoot 'update-config.json'), ($updateConfig | ConvertTo-Json))
        }
        Register-SkillholdTasks -Paths $Paths -Version ([string]$manifest.version)
        Register-SkillholdUpdaterTask -Paths $Paths
        if (-not $NoStart) {
            Start-SkillholdTasks -Paths $Paths
        }
        Write-Output ('Installed Skillhold client ' + [string]$manifest.version + ' for the current Windows user.')
        Write-Output 'Config, state, shared skills and the device credential were preserved.'
        if (Test-Path -LiteralPath (Join-Path $Paths.ConfigRoot 'device.json') -PathType Leaf) {
            Write-Output 'This computer is paired. The installer never asks for or stores an owner password.'
        }
        else {
            Write-Output "Pair this computer before relying on background sync: $agentPath pair --server <https-url> --config-root `"$($Paths.ConfigRoot)`" --data-root `"$($Paths.DataRoot)`""
        }
    }
    finally {
        if (Test-Path -LiteralPath $temporaryRoot) {
            Remove-Item -LiteralPath $temporaryRoot -Recurse -Force
        }
    }
}

function Show-SkillholdWindowsStatus {
    param([Parameter(Mandatory = $true)][pscustomobject]$Paths)

    $version = Get-SkillholdCurrentVersion -Paths $Paths
    Write-Output ('Install root: ' + $Paths.InstallRoot)
    Write-Output ('Data root: ' + $Paths.DataRoot)
    Write-Output ('Current version: ' + $(if ($null -eq $version) { 'none' } else { $version }))
    Write-Output ('Paired: ' + $(if (Test-Path -LiteralPath (Join-Path $Paths.ConfigRoot 'device.json')) { 'yes' } else { 'no' }))
    foreach ($name in @('BackgroundAgent', 'Tray')) {
        $task = Get-SkillholdTask -Paths $Paths -Name $name
        if ($null -eq $task) {
            Write-Output ($name + ': not registered')
        }
        else {
            Write-Output ($name + ': ' + [string]$task.State)
        }
    }
}

function Assert-SkillholdUpdateCanUninstall {
    param([Parameter(Mandatory = $true)][pscustomobject]$Paths)

    # A request can exist before the helper creates its journal. Preserve both.
    $requestPath = Join-Path $Paths.StateRoot 'update-request.json'
    if (Test-Path -LiteralPath $requestPath -ErrorAction Stop) {
        throw 'An update request is pending. Resume the update before uninstalling.'
    }
    $journalPath = Join-Path $Paths.StateRoot 'update-journal.json'
    if (Test-Path -LiteralPath $journalPath -ErrorAction Stop) {
        try {
            $item = Get-Item -LiteralPath $journalPath -Force -ErrorAction Stop
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw 'Invalid journal file.' }
            $journal = Get-Content -LiteralPath $journalPath -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
            if ($null -eq $journal -or $journal -is [array] -or
                $journal.state -cnotin @('healthy', 'failed', 'rolled-back')) { throw 'Nonterminal or invalid journal.' }
        }
        catch {
            throw 'Update recovery state is pending or unreadable. Resume or repair the update before uninstalling.'
        }
    }
}

function Uninstall-SkillholdWindowsClient {
    param([Parameter(Mandatory = $true)][pscustomobject]$Paths)

    Assert-SkillholdUpdateCanUninstall -Paths $Paths
    # Keep registrations and recovery files until stopped processes release their
    # state locks. Holding both locks prevents helper/agent startup during removal.
    Stop-SkillholdUpdaterTask -Paths $Paths
    Stop-SkillholdTasks -Paths $Paths -PreserveRegistration | Out-Host
    $locks = @()
    try {
        New-Item -ItemType Directory -Path $Paths.StateRoot -Force | Out-Null
        foreach ($name in @('updater.lock', 'background-service.lock')) {
            $locks += [IO.FileStream]::new((Join-Path $Paths.StateRoot $name), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        }
        Assert-SkillholdUpdateCanUninstall -Paths $Paths
        Stop-SkillholdTasks -Paths $Paths | Out-Host
        Remove-SkillholdUpdaterTask -Paths $Paths
        Remove-Item -LiteralPath (Join-Path $Paths.ConfigRoot 'update-config.json') -Force -ErrorAction SilentlyContinue
        if (-not $KeepOwnedLinks) {
            Remove-SkillholdOwnedLinks -Paths $Paths | Out-Host
        }
        Write-Output (Remove-SkillholdVersionedInstall -Paths $Paths)
    }
    finally {
        foreach ($lock in $locks) { $lock.Dispose() }
    }
    Write-Output 'Config, state, shared skills, preferences and device credentials were preserved.'
    Write-Output 'Credential revocation remains an explicit dashboard action.'
}

try {
    Assert-SkillholdPowerShell
    $paths = Get-SkillholdWindowsPaths -InstallRoot $InstallRoot -DataRoot $DataRoot
    switch ($Operation) {
        'Status' {
            Show-SkillholdWindowsStatus -Paths $paths
        }
        'Uninstall' {
            Uninstall-SkillholdWindowsClient -Paths $paths
        }
        'Repair' {
            $current = Get-SkillholdCurrentVersion -Paths $paths
            if ($null -eq $current) {
                throw 'Repair requires an existing Skillhold installation. Run Install first.'
            }
            Assert-SkillholdInstallRootOwnership -Paths $paths
            Protect-SkillholdDirectory -Path $paths.DataRoot
            Protect-SkillholdDirectory -Path $paths.InstallRoot
            Register-SkillholdTasks -Paths $paths -Version $current
            if (-not $NoStart) {
                Start-SkillholdTasks -Paths $paths
            }
            Write-Output ('Repaired Skillhold lifecycle tasks for version ' + $current + '.')
        }
        default {
            $origin = Get-SkillholdHttpsOrigin
            $server = Get-SkillholdHttpsServer
            Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $origin -PairServer $server -AllowDevelopmentManifest:$AllowDevelopment
        }
    }
}
catch {
    Write-Error ('Skillhold Windows installation failed closed: ' + $_.Exception.Message)
    exit 1
}
