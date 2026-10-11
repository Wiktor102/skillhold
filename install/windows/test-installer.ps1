[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-True {
    param([bool]$Condition, [string]$Message)
    if (-not $Condition) {
        throw $Message
    }
}

function Assert-Throws {
    param([scriptblock]$Action, [string]$Message)
    $threw = $false
    try {
        & $Action
    }
    catch {
        $threw = $true
    }
    Assert-True $threw $Message
}

function Write-ZipEntry {
    param(
        [Parameter(Mandatory = $true)]
        [IO.Compression.ZipArchive]$Archive,
        [Parameter(Mandatory = $true)]
        [string]$Name,
        [string]$Content = 'fixture',
        [int]$ExternalAttributes = 0
    )

    $entry = $Archive.CreateEntry($Name)
    $entry.ExternalAttributes = $ExternalAttributes
    $bytes = [Text.Encoding]::UTF8.GetBytes($Content)
    $stream = $entry.Open()
    try {
        $stream.Write($bytes, 0, $bytes.Length)
    }
    finally {
        $stream.Dispose()
    }
}

function New-Archive {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,
        [Parameter(Mandatory = $true)]
        [scriptblock]$Populate
    )

    $archive = [IO.Compression.ZipFile]::Open($Path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        & $Populate $archive
    }
    finally {
        $archive.Dispose()
    }
}

function Sign-Manifest {
    param(
        [Parameter(Mandatory = $true)]
        [Collections.IDictionary]$Manifest,
        [Parameter(Mandatory = $true)]
        [Security.Cryptography.RSA]$Rsa
    )

    $json = $Manifest | ConvertTo-Json -Depth 8 -Compress
    $bytes = [Text.UTF8Encoding]::new($false).GetBytes($json)
    $signature = $Rsa.SignData(
        $bytes,
        [Security.Cryptography.HashAlgorithmName]::SHA256,
        [Security.Cryptography.RSASignaturePadding]::Pss)
    [pscustomobject]@{ Bytes = $bytes; Signature = [Convert]::ToBase64String($signature) }
}

# Import only pure installer function definitions. Executing install.ps1 itself
# would attempt Windows identity and Task Scheduler operations on this test host.
$sourcePath = Join-Path $PSScriptRoot '..\install.ps1'
$parseErrors = $null
$tokens = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($sourcePath, [ref]$tokens, [ref]$parseErrors)
Assert-True ($parseErrors.Count -eq 0) 'install.ps1 did not parse.'
$requiredFunctions = @(
    'Get-SkillholdTransportUri',
    'Test-SkillholdDevelopmentInstallMatches',
    'Open-SkillholdStateLocks',
    'Get-SkillholdUpdateConfigText',
    'Test-SkillholdUpdaterMatches',
    'Assert-SkillholdOwnedDevelopmentRelease',
    'Save-SkillholdDevelopmentUpdaterState',
    'Restore-SkillholdDevelopmentUpdaterState',
    'Move-SkillholdDevelopmentRelease',
    'Test-SkillholdTransportScheme',
    'Get-SkillholdHttpsOrigin',
    'Get-SkillholdHttpsServer',
    'Assert-SkillholdManifest',
    'Assert-SkillholdArtifact',
    'Get-SkillholdReleaseUrl',
    'Get-SkillholdArtifactUrl',
    'Assert-SkillholdZipEntryName',
    'Test-SkillholdZipEntrySymlink',
    'Expand-SkillholdWindowsArtifact',
    'Test-SkillholdExtractedTreeMatches')
$definitions = @($ast.FindAll(
        { param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] },
        $true) | Where-Object Name -in $requiredFunctions)
Assert-True ($definitions.Count -eq $requiredFunctions.Count) 'Pure installer test functions were not found.'
. ([scriptblock]::Create(($definitions | ForEach-Object { $_.Extent.Text }) -join "`n"))

$AllowDevelopment = $false
$AllowHttp = $false
$Origin = 'http://127.0.0.1:5173/api/development/downloads'
$Server = 'http://127.0.0.1:5173'
Assert-Throws { Get-SkillholdHttpsOrigin } 'HTTP downloads were accepted by default.'
Assert-Throws { Get-SkillholdHttpsServer } 'HTTP pairing was accepted by default.'
$AllowHttp = $true
Assert-Throws { Get-SkillholdHttpsOrigin } 'AllowHttp was accepted without development trust.'
$AllowDevelopment = $true
Assert-True ((Get-SkillholdHttpsOrigin) -eq $Origin) 'Explicit development HTTP origin was rejected.'
Assert-True ((Get-SkillholdHttpsServer) -eq $Server) 'Explicit development HTTP server was rejected.'
$AllowDevelopment = $false
$AllowHttp = $false

$versionedManifestUri = Get-SkillholdReleaseUrl -BaseOrigin 'https://releases.example.test/skillhold' -RequestedVersion '0.6.0'
Assert-True ($versionedManifestUri -eq 'https://releases.example.test/skillhold/0.6.0/release.json') 'Versioned manifest URL changed unexpectedly.'
$versionedArtifactUri = Get-SkillholdArtifactUrl -ManifestUri $versionedManifestUri -FileName 'skillhold-client-0.6.0-windows-x64.zip'
Assert-True ($versionedArtifactUri -eq 'https://releases.example.test/skillhold/0.6.0/skillhold-client-0.6.0-windows-x64.zip') 'Artifact URL was not resolved beside its versioned manifest.'
Assert-Throws { Get-SkillholdArtifactUrl -ManifestUri $versionedManifestUri -FileName '../outside.zip' } 'Artifact URL traversal was accepted.'

$lifecyclePath = Join-Path $PSScriptRoot 'WindowsLifecycle.ps1'
$lifecycleErrors = $null
$lifecycleTokens = $null
$lifecycleAst = [System.Management.Automation.Language.Parser]::ParseFile($lifecyclePath, [ref]$lifecycleTokens, [ref]$lifecycleErrors)
Assert-True ($lifecycleErrors.Count -eq 0) 'WindowsLifecycle.ps1 did not parse.'
$lifecycleNames = @('Write-SkillholdReleaseFileTree', 'Assert-SkillholdInstallRootOwnership', 'Get-SkillholdReleaseFileTree', 'Test-SkillholdStoredReleaseFileTree', 'Remove-SkillholdVersionedInstall', 'Test-SkillholdTaskOwnership', 'Test-SkillholdTaskUserIdentity', 'Test-SkillholdTaskDefinitionOwnership', 'Stop-SkillholdTasks')
$lifecycleDefinitions = @($lifecycleAst.FindAll(
        { param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] },
        $true) | Where-Object Name -in $lifecycleNames)
Assert-True ($lifecycleDefinitions.Count -eq $lifecycleNames.Count) 'Pure lifecycle uninstall functions were not found.'
. ([scriptblock]::Create(($lifecycleDefinitions | ForEach-Object { $_.Extent.Text }) -join "`n"))

# Rebuilt development archives may have the same display version and new hashes.
$refreshRoot = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-refresh-' + [Guid]::NewGuid().ToString('N'))
try {
    $oldRoot = Join-Path $refreshRoot '0.7.0-dev.synthetic'
    $stage = Join-Path $refreshRoot 'stage'
    New-Item -ItemType Directory -Path $oldRoot, $stage -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $oldRoot 'synthetic-agent'), 'old development bytes')
    [IO.File]::WriteAllText((Join-Path $oldRoot '.skillhold-artifact-sha256'), ('a' * 64))
    Write-SkillholdReleaseFileTree -Root $oldRoot -ArtifactSha256 ('a' * 64) -Trust development
    [IO.File]::WriteAllText((Join-Path $stage 'synthetic-agent'), 'rebuilt development bytes')
    $pending = Join-Path $refreshRoot 'pending-edit'
    [IO.File]::WriteAllText($pending, 'synthetic pending content')
    $backup = Move-SkillholdDevelopmentRelease -VersionRoot $oldRoot -Staging $stage
    Assert-True ((Get-Content -LiteralPath (Join-Path $oldRoot 'synthetic-agent') -Raw) -eq 'rebuilt development bytes') 'Changed development archive was not published.'
    Assert-True ((Get-Content -LiteralPath (Join-Path $backup 'synthetic-agent') -Raw) -eq 'old development bytes') 'Previous development archive was not preserved for rollback.'
    Assert-True ((Get-Content -LiteralPath $pending -Raw) -eq 'synthetic pending content') 'Development refresh touched pending content.'
    $production = Join-Path $refreshRoot 'production'
    New-Item -ItemType Directory -Path $production -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $production 'synthetic-agent'), 'production bytes')
    [IO.File]::WriteAllText((Join-Path $production '.skillhold-artifact-sha256'), ('b' * 64))
    Write-SkillholdReleaseFileTree -Root $production -ArtifactSha256 ('b' * 64)
    Assert-Throws { Move-SkillholdDevelopmentRelease -VersionRoot $production -Staging $oldRoot } 'Development refresh replaced an immutable production tree.'
    # Simulate registration failing after all mutable updater artifacts publish.
    $snapshotPaths = [pscustomobject]@{ InstallRoot = (Join-Path $refreshRoot 'app'); ConfigRoot = (Join-Path $refreshRoot 'config') }
    $stable = Join-Path $snapshotPaths.InstallRoot 'updater'
    New-Item -ItemType Directory -Path $stable, $snapshotPaths.ConfigRoot -Force | Out-Null
    [IO.File]::WriteAllText((Join-Path $stable 'synthetic-helper'), 'previous helper')
    [IO.File]::WriteAllText((Join-Path $snapshotPaths.ConfigRoot 'update-config.json'), '{"currentVersion":"0.7.0-dev.previous"}')
    [IO.File]::WriteAllText((Join-Path $snapshotPaths.ConfigRoot 'release-public-key.pem'), 'previous pinned key fixture')
    $savedUpdater = @(Save-SkillholdDevelopmentUpdaterState -Paths $snapshotPaths -BackupRoot (Join-Path $refreshRoot 'updater-snapshot'))
    try {
        [IO.File]::WriteAllText((Join-Path $stable 'synthetic-helper'), 'new helper')
        [IO.File]::WriteAllText((Join-Path $stable 'new-sidecar'), 'new sidecar')
        [IO.File]::WriteAllText((Join-Path $snapshotPaths.ConfigRoot 'update-config.json'), '{"currentVersion":"0.7.0-dev.new"}')
        [IO.File]::WriteAllText((Join-Path $snapshotPaths.ConfigRoot 'release-public-key.pem'), 'new pinned key fixture')
        throw 'Synthetic late task registration failure.'
    }
    catch {
        Restore-SkillholdDevelopmentUpdaterState -Entries $savedUpdater
    }
    Assert-True ((Get-Content -LiteralPath (Join-Path $stable 'synthetic-helper') -Raw) -eq 'previous helper') 'Late rollback left changed helper bytes.'
    Assert-True (-not (Test-Path -LiteralPath (Join-Path $stable 'new-sidecar'))) 'Late rollback left a new helper sidecar.'
    Assert-True ((Get-Content -LiteralPath (Join-Path $snapshotPaths.ConfigRoot 'update-config.json') -Raw) -eq '{"currentVersion":"0.7.0-dev.previous"}') 'Late rollback left a mismatched updater version.'
    Assert-True ((Get-Content -LiteralPath (Join-Path $snapshotPaths.ConfigRoot 'release-public-key.pem') -Raw) -eq 'previous pinned key fixture') 'Late rollback changed updater trust.'

}
finally {
    Remove-Item -LiteralPath $refreshRoot -Recurse -Force -ErrorAction SilentlyContinue
}


$xmlFixture = '<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Principals><Principal><UserId>S-1-5-21-100-200-300-400</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals><Triggers><LogonTrigger><UserId>S-1-5-21-100-200-300-400</UserId></LogonTrigger></Triggers></Task>'
$allowedUsers = @('S-1-5-21-100-200-300-400', 'synthetic-user')
Assert-True (Test-SkillholdTaskDefinitionOwnership -Definition $xmlFixture -AllowedUserIds $allowedUsers) 'Namespaced Task Scheduler XML was rejected.'
foreach ($replacement in @(
    @('LeastPrivilege', 'HighestAvailable'),
    @('InteractiveToken', 'Password'),
    @('LogonTrigger', 'BootTrigger'),
    @('S-1-5-21-100-200-300-400', 'S-1-5-18')
)) {
    Assert-True (-not (Test-SkillholdTaskDefinitionOwnership -Definition $xmlFixture.Replace($replacement[0], $replacement[1]) -AllowedUserIds $allowedUsers)) 'Unrelated Task Scheduler XML was accepted.'
}

# A stop failure must abort uninstall before any task or binary is removed.
$uninstallDefinition = $ast.FindAll(
    { param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] },
    $true) | Where-Object Name -in @('Uninstall-SkillholdWindowsClient', 'Assert-SkillholdUpdateCanUninstall')
. ([scriptblock]::Create(($uninstallDefinition | ForEach-Object { $_.Extent.Text }) -join "`n"))
$script:SkillholdBackgroundTaskName = 'BackgroundAgent'
$script:SkillholdTrayTaskName = 'Tray'
$script:stopCalls = @()
$script:unregisterCalls = @()
$script:removedLinks = $false
$script:removedBinaries = $false
$script:failStop = $true
$script:createRequestOnStop = $false
$KeepOwnedLinks = $false
function Get-SkillholdTask { param($Paths, $Name) [pscustomobject]@{ TaskName = $Name } }
function Test-SkillholdTaskOwnership { param($Task, $Paths, $Name) $true }
function Stop-ScheduledTask {
    [CmdletBinding()]
    param($TaskPath, $TaskName)
    $script:stopCalls += $TaskName
    if ($script:failStop -and $TaskName -eq 'Tray') { Write-Error 'Synthetic stop failure.' }
}
function Unregister-ScheduledTask {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param($TaskPath, $TaskName)
    $script:unregisterCalls += $TaskName
}
function Remove-SkillholdOwnedLinks { param($Paths) $script:removedLinks = $true }
function Remove-SkillholdVersionedInstall { param($Paths) $script:removedBinaries = $true }
function Stop-SkillholdUpdaterTask {
    param($Paths)
    if ($script:failUpdaterStop) { throw 'Synthetic updater stop failure.' }
    if ($script:createRequestOnStop) { [IO.File]::WriteAllText((Join-Path $Paths.StateRoot 'update-request.json'), '{}') }
}
function Remove-SkillholdUpdaterTask { param($Paths) }
$stopState = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-uninstall-state-' + [guid]::NewGuid().ToString('N'))
$stopPaths = [pscustomobject]@{ StateRoot = $stopState; TaskPath = '\Skillhold\synthetic\'; ConfigRoot = (Join-Path ([IO.Path]::GetTempPath()) ('skillhold-unused-config-' + [guid]::NewGuid().ToString('N'))) }
New-Item -ItemType Directory -Path $stopState -Force | Out-Null
New-Item -ItemType Directory -Path $stopPaths.ConfigRoot -Force | Out-Null
$configFile = Join-Path $stopPaths.ConfigRoot 'update-config.json'
[IO.File]::WriteAllText($configFile, 'synthetic recovery configuration')
foreach ($case in @(
    @('update-request.json', '{}'),
    @('update-journal.json', '{"state":"restarting"}'),
    @('update-journal.json', '{'),
    @('update-journal.json', '{"state":"HEALTHY"}'),
    @('update-journal.json', '{}'),
    @('update-journal.json', 'null')
)) {
    $stateFile = Join-Path $stopState $case[0]
    [IO.File]::WriteAllText($stateFile, $case[1])
    Assert-Throws { Uninstall-SkillholdWindowsClient -Paths $stopPaths } 'Unsafe update state permitted uninstall.'
    Assert-True ($script:stopCalls.Count -eq 0 -and $script:unregisterCalls.Count -eq 0 -and -not $script:removedBinaries -and -not $script:removedLinks) 'Unsafe update state changed registration or recovery files.'
    Assert-True (Test-Path -LiteralPath $configFile) 'Unsafe update state removed recovery configuration.'
    Remove-Item -LiteralPath $stateFile -Force
}
$journalFile = Join-Path $stopState 'update-journal.json'
New-Item -ItemType Directory -Path $journalFile | Out-Null
Assert-Throws { Uninstall-SkillholdWindowsClient -Paths $stopPaths } 'Unreadable journal permitted uninstall.'
Remove-Item -LiteralPath $journalFile -Force
$script:failUpdaterStop = $true
Assert-Throws { Uninstall-SkillholdWindowsClient -Paths $stopPaths } 'Uninstall ignored an updater stop failure.'
Assert-True ($script:stopCalls.Count -eq 0 -and $script:unregisterCalls.Count -eq 0) 'Uninstall changed agent tasks before the updater stopped.'
$script:failUpdaterStop = $false
Assert-Throws { Uninstall-SkillholdWindowsClient -Paths $stopPaths } 'Uninstall ignored a stop failure.'
Assert-True ($script:stopCalls.Count -eq 2) 'Both owned tasks were not asked to stop.'
Assert-True ($script:unregisterCalls.Count -eq 0) 'Uninstall removed a registration before all stops succeeded.'
Assert-True (-not $script:removedLinks -and -not $script:removedBinaries) 'Uninstall deleted files after a stop failure.'
$script:failStop = $false
$script:createRequestOnStop = $true
Assert-Throws { Uninstall-SkillholdWindowsClient -Paths $stopPaths } 'Request created while stopping permitted uninstall.'
Assert-True ($script:unregisterCalls.Count -eq 0 -and -not $script:removedBinaries -and (Test-Path -LiteralPath $configFile)) 'Post-stop request lost recovery support.'
$script:createRequestOnStop = $false
Remove-Item -LiteralPath (Join-Path $stopState 'update-request.json') -Force
foreach ($lockName in @('updater.lock', 'background-service.lock')) {
    $heldLock = [IO.FileStream]::new((Join-Path $stopState $lockName), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
    try {
        Assert-Throws { Uninstall-SkillholdWindowsClient -Paths $stopPaths } 'Running recovery process permitted uninstall.'
        Assert-True ($script:unregisterCalls.Count -eq 0 -and -not $script:removedBinaries -and (Test-Path -LiteralPath $configFile)) 'Busy recovery lock lost recovery support.'
    }
    finally { $heldLock.Dispose() }
}
[IO.File]::WriteAllText((Join-Path $stopState 'update-journal.json'), '{"state":"healthy"}')
Uninstall-SkillholdWindowsClient -Paths $stopPaths | Out-Null
Assert-True ($script:unregisterCalls.Count -eq 2 -and $script:removedLinks -and $script:removedBinaries) 'Successful stops did not permit uninstall.'
Remove-Item -LiteralPath $stopState -Recurse -Force
Remove-Item -LiteralPath $stopPaths.ConfigRoot -Recurse -Force
foreach ($mock in @('Get-SkillholdTask', 'Test-SkillholdTaskOwnership', 'Stop-ScheduledTask', 'Unregister-ScheduledTask', 'Remove-SkillholdOwnedLinks', 'Remove-SkillholdVersionedInstall', 'Stop-SkillholdUpdaterTask', 'Remove-SkillholdUpdaterTask')) {
    Remove-Item ('Function:' + $mock)
}
. ([scriptblock]::Create(($lifecycleDefinitions | ForEach-Object { $_.Extent.Text }) -join "`n"))

# Ownership must accept the real CIM enum representation and namespaced XML.
# Windows path and identity APIs require the native job for these assertions.
if ($IsWindows) {
    function Export-ScheduledTask {
        [CmdletBinding()]
        param([Parameter(ValueFromPipeline = $true)][object]$InputObject)
        process { $script:taskXml }
    }
    $fixtureSid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
    $taskPaths = [pscustomobject]@{
        TaskPath = '\Skillhold\' + $fixtureSid + '\'
        UserSid = $fixtureSid
        VersionsRoot = 'C:\synthetic\app\versions'
        ConfigRoot = 'C:\synthetic\config'
        DataRoot = 'C:\synthetic'
    }
    $taskFixture = [pscustomobject]@{
        TaskPath = $taskPaths.TaskPath
        TaskName = 'BackgroundAgent'
        Principal = [pscustomobject]@{ UserId = $fixtureSid; RunLevel = 0; LogonType = 3 }
        Actions = @([pscustomobject]@{
            Execute = 'C:\synthetic\app\versions\0.6.0\bin\Skillhold.Agent.exe'
            WorkingDirectory = 'C:\synthetic\app\versions\0.6.0\bin'
            Arguments = 'run --config-root "C:\synthetic\config" --data-root "C:\synthetic"'
        })
    }
    $script:taskXml = '<Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Principals><Principal><UserId>' + $fixtureSid + '</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals><Triggers><LogonTrigger><UserId>' + $fixtureSid + '</UserId></LogonTrigger></Triggers></Task>'
    $validTaskXml = $script:taskXml
    Assert-True (Test-SkillholdTaskOwnership -Task $taskFixture -Paths $taskPaths -Name BackgroundAgent) 'Real numeric CIM principal values were rejected.'
    $currentAccount = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $shortAccount = $currentAccount.Substring($currentAccount.LastIndexOf('\') + 1)
    $taskFixture.Principal.UserId = $shortAccount
    # Native export uses a short principal name and a qualified trigger name.
    $script:taskXml = $validTaskXml.Replace('<Principal><UserId>' + $fixtureSid, '<Principal><UserId>' + $shortAccount).Replace('<LogonTrigger><UserId>' + $fixtureSid, '<LogonTrigger><UserId>' + $currentAccount)
    Assert-True (Test-SkillholdTaskOwnership -Task $taskFixture -Paths $taskPaths -Name BackgroundAgent) 'Scheduler-normalized local account names were rejected.'
    Assert-True (-not (Test-SkillholdTaskUserIdentity -UserId 'skillhold-fixture-nonexistent-account' -AllowedUserIds @($fixtureSid))) 'An unresolved account was accepted.'
    Assert-True (-not (Test-SkillholdTaskUserIdentity -UserId 'S-1-5-18' -AllowedUserIds @($fixtureSid))) 'Another account SID was accepted.'
    Assert-True (-not (Test-SkillholdTaskUserIdentity -UserId ('skillhold-fixture-domain\' + $shortAccount) -AllowedUserIds @($fixtureSid))) 'An unrelated domain with the same account name was accepted.'
    $taskFixture.Principal.UserId = $fixtureSid
    foreach ($replacement in @(
        @('LeastPrivilege', 'HighestAvailable'),
        @('InteractiveToken', 'Password'),
        @('LogonTrigger', 'BootTrigger'),
        @($fixtureSid, 'S-1-5-18')
    )) {
        $script:taskXml = $validTaskXml.Replace($replacement[0], $replacement[1])
        Assert-True (-not (Test-SkillholdTaskOwnership -Task $taskFixture -Paths $taskPaths -Name BackgroundAgent)) 'Unrelated task principal or trigger was accepted.'
    }
    $script:taskXml = $validTaskXml
    $taskFixture.Actions[0].Execute = 'C:\unmanaged\Skillhold.Agent.exe'
    Assert-True (-not (Test-SkillholdTaskOwnership -Task $taskFixture -Paths $taskPaths -Name BackgroundAgent)) 'Unmanaged task action was accepted.'
    Remove-Item Function:Export-ScheduledTask
}

    $root = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-installer-test-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root -Force | Out-Null
try {
    Add-Type -AssemblyName System.IO.Compression
    Add-Type -AssemblyName System.IO.Compression.FileSystem

    $validArchive = Join-Path $root 'valid.zip'
    New-Archive -Path $validArchive -Populate {
        param($archive)
        Write-ZipEntry -Archive $archive -Name 'bin/Skillhold.Agent.exe' -Content 'agent'
        Write-ZipEntry -Archive $archive -Name 'bin/Skillhold.Tray.exe' -Content 'tray'
        Write-ZipEntry -Archive $archive -Name 'version.json' -Content '{"version":"0.6.0"}'
    }
    $validStage = Join-Path $root 'valid-stage'
    New-Item -ItemType Directory -Path $validStage -Force | Out-Null
    Expand-SkillholdWindowsArtifact -ArchivePath $validArchive -Destination $validStage
    Assert-True (Test-Path (Join-Path $validStage 'bin/Skillhold.Agent.exe')) 'Valid agent entry was not extracted.'
    Assert-True (Test-Path (Join-Path $validStage 'bin/Skillhold.Tray.exe')) 'Valid tray entry was not extracted.'

    foreach ($case in @(
        [pscustomobject]@{ Name = 'traversal'; Entry = '../escape.txt'; Attributes = 0 },
        [pscustomobject]@{ Name = 'reserved'; Entry = 'bin/CON.txt'; Attributes = 0 },
        [pscustomobject]@{ Name = 'reparse'; Entry = 'bin/link'; Attributes = 0x400 }
    )) {
        $archivePath = Join-Path $root ($case.Name + '.zip')
        New-Archive -Path $archivePath -Populate {
            param($archive)
            Write-ZipEntry -Archive $archive -Name 'bin/Skillhold.Agent.exe' -Content 'agent'
            Write-ZipEntry -Archive $archive -Name 'bin/Skillhold.Tray.exe' -Content 'tray'
            Write-ZipEntry -Archive $archive -Name $case.Entry -Content 'unsafe' -ExternalAttributes $case.Attributes
        }
        $destination = Join-Path $root ($case.Name + '-stage')
        New-Item -ItemType Directory -Path $destination -Force | Out-Null
        Assert-Throws { Expand-SkillholdWindowsArtifact -ArchivePath $archivePath -Destination $destination } "$($case.Name) archive was accepted."
    }

    $duplicateArchive = Join-Path $root 'duplicate.zip'
    New-Archive -Path $duplicateArchive -Populate {
        param($archive)
        Write-ZipEntry -Archive $archive -Name 'bin/Skillhold.Agent.exe' -Content 'agent'
        Write-ZipEntry -Archive $archive -Name 'BIN/SKILLHOLD.AGENT.EXE' -Content 'duplicate'
        Write-ZipEntry -Archive $archive -Name 'bin/Skillhold.Tray.exe' -Content 'tray'
    }
    $duplicateDestination = Join-Path $root 'duplicate-stage'
    New-Item -ItemType Directory -Path $duplicateDestination -Force | Out-Null
    Assert-Throws { Expand-SkillholdWindowsArtifact -ArchivePath $duplicateArchive -Destination $duplicateDestination } 'Case-insensitive duplicate archive paths were accepted.'

    $actualStage = Join-Path $root 'actual-stage'
    Copy-Item -LiteralPath $validStage -Destination $actualStage -Recurse
    Set-Content -LiteralPath (Join-Path $actualStage 'bin/Skillhold.Agent.exe') -Value 'tampered' -NoNewline
    Set-Content -LiteralPath (Join-Path $actualStage '.skillhold-artifact-sha256') -Value ('a' * 64) -NoNewline
    Assert-True (-not (Test-SkillholdExtractedTreeMatches -ExpectedRoot $validStage -ActualRoot $actualStage)) 'Tampered release files were accepted as matching.'

    $rsa = [Security.Cryptography.RSA]::Create(3072)
    try {
        $artifactBytes = [Text.Encoding]::UTF8.GetBytes('synthetic archive')
        $manifest = [ordered]@{
            schemaVersion = 1
            version = '0.6.0'
            publishedAt = '2026-10-04T00:00:00Z'
            protocol = [ordered]@{ minimum = 1; maximum = 1 }
            trust = 'production'
            artifacts = @([ordered]@{
                component = 'client'
                platform = 'windows'
                architecture = 'x64'
                fileName = 'skillhold-client-0.6.0-windows-x64.zip'
                sha256 = ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($artifactBytes))).ToLowerInvariant()
                sizeBytes = $artifactBytes.Length
            })
        }
        $signed = Sign-Manifest -Manifest $manifest -Rsa $rsa
        $publicKey = $rsa.ExportSubjectPublicKeyInfoPem()
        $verified = Assert-SkillholdManifest -ManifestBytes $signed.Bytes -SignatureText $signed.Signature -PublicKey $publicKey
        Assert-True ([string]$verified.version -eq '0.6.0') 'A valid signed production manifest did not verify.'
        $tampered = [byte[]]$signed.Bytes.Clone()
        $tampered[$tampered.Length - 2] = [byte]([int]$tampered[$tampered.Length - 2] -bxor 1)
        Assert-Throws { Assert-SkillholdManifest -ManifestBytes $tampered -SignatureText $signed.Signature -PublicKey $publicKey } 'Manifest bytes changed after signing were accepted.'

        $development = [ordered]@{}
        foreach ($key in $manifest.Keys) { $development[$key] = $manifest[$key] }
        $development.version = '0.7.0-dev.abcdef0'
        $devVersionSigned = Sign-Manifest -Manifest $development -Rsa $rsa
        Assert-Throws { Assert-SkillholdManifest -ManifestBytes $devVersionSigned.Bytes -SignatureText $devVersionSigned.Signature -PublicKey $publicKey } 'A development version with production trust was accepted.'
        $development.trust = 'development'
        $developmentSigned = Sign-Manifest -Manifest $development -Rsa $rsa
        Assert-Throws { Assert-SkillholdManifest -ManifestBytes $developmentSigned.Bytes -SignatureText $developmentSigned.Signature -PublicKey $publicKey } 'Development trust was accepted without explicit opt-in.'
        $null = Assert-SkillholdManifest -ManifestBytes $developmentSigned.Bytes -SignatureText $developmentSigned.Signature -PublicKey $publicKey -AllowDevelopmentManifest

        $missingTrust = [ordered]@{}
        foreach ($key in $manifest.Keys) {
            if ($key -ne 'trust') { $missingTrust[$key] = $manifest[$key] }
        }
        $missingTrustSigned = Sign-Manifest -Manifest $missingTrust -Rsa $rsa
        Assert-Throws { Assert-SkillholdManifest -ManifestBytes $missingTrustSigned.Bytes -SignatureText $missingTrustSigned.Signature -PublicKey $publicKey } 'A manifest without an explicit trust mode was accepted.'
    }
    finally {
        $rsa.Dispose()
    }

    $savedLocalAppData = $env:LOCALAPPDATA
    $fixtureLocalAppData = Join-Path $root 'fixture-localappdata'
    $env:LOCALAPPDATA = $fixtureLocalAppData
    try {
        $fixtureInstallRoot = Join-Path $fixtureLocalAppData 'Skillhold\app'
        $fixtureVersionsRoot = Join-Path $fixtureInstallRoot 'versions'
        $fixtureVersionRoot = Join-Path $fixtureVersionsRoot '0.6.0'
        New-Item -ItemType Directory -Path (Join-Path $fixtureVersionRoot 'bin') -Force | Out-Null
        $fixtureFile = Join-Path $fixtureVersionRoot 'bin/Skillhold.Agent.exe'
        [IO.File]::WriteAllText($fixtureFile, 'original', [Text.UTF8Encoding]::new($false))
        $fixtureHash = (Get-FileHash -LiteralPath $fixtureFile -Algorithm SHA256).Hash.ToLowerInvariant()
        $artifactHash = 'a' * 64
        [IO.File]::WriteAllText((Join-Path $fixtureVersionRoot '.skillhold-artifact-sha256'), $artifactHash)
        $fixtureMetadata = [ordered]@{
            schemaVersion = 1
            artifactSha256 = $artifactHash
            files = @([ordered]@{
                path = 'bin/Skillhold.Agent.exe'
                sha256 = $fixtureHash
                sizeBytes = 8
            })
        }
        [IO.File]::WriteAllText(
            (Join-Path $fixtureVersionRoot '.skillhold-release-files.json'),
            ($fixtureMetadata | ConvertTo-Json -Depth 8 -Compress),
            [Text.UTF8Encoding]::new($false))
        [IO.File]::WriteAllText((Join-Path $fixtureInstallRoot '.skillhold-install-root'), 'Skillhold per-user application root v1')
        [IO.File]::WriteAllText((Join-Path $fixtureInstallRoot 'current.json'), '{"version":"0.6.0"}')
        [IO.File]::WriteAllText($fixtureFile, 'tampered', [Text.UTF8Encoding]::new($false))
        $fixturePaths = [pscustomobject]@{
            InstallRoot = $fixtureInstallRoot
            VersionsRoot = $fixtureVersionsRoot
            CurrentVersionPath = Join-Path $fixtureInstallRoot 'current.json'
            InstallMarkerPath = Join-Path $fixtureInstallRoot '.skillhold-install-root'
        }
        $uninstallResult = Remove-SkillholdVersionedInstall -Paths $fixturePaths
        Assert-True (Test-Path -LiteralPath $fixtureVersionRoot -PathType Container) 'Uninstall removed a modified marked version tree.'
        Assert-True ([string]$uninstallResult -match 'preserved') 'Uninstall did not report preservation of a modified version tree.'
        Assert-SkillholdInstallRootOwnership -Paths $fixturePaths
        # A clean version is removable, while the stable helper and unrelated
        # files must retain the verified marker required by reinstall.
        [IO.File]::WriteAllText($fixtureFile, 'original', [Text.UTF8Encoding]::new($false))
        $updaterRoot = Join-Path $fixtureInstallRoot 'updater'
        New-Item -ItemType Directory -Path $updaterRoot -Force | Out-Null
        $helperFile = Join-Path $updaterRoot 'Skillhold.Updater.exe'
        [IO.File]::WriteAllText($helperFile, 'synthetic helper')
        $unrelatedFile = Join-Path $fixtureInstallRoot 'unrelated.txt'
        [IO.File]::WriteAllText($unrelatedFile, 'preserve me')
        Remove-SkillholdVersionedInstall -Paths $fixturePaths | Out-Null
        Assert-True (-not (Test-Path -LiteralPath $fixtureVersionRoot)) 'Clean version remained after uninstall.'
        Assert-True (Test-Path -LiteralPath $helperFile) 'Stable helper was removed without verified ownership.'
        Assert-True ((Get-Content -LiteralPath $unrelatedFile -Raw) -eq 'preserve me') 'Unrelated content changed.'
        Assert-SkillholdInstallRootOwnership -Paths $fixturePaths

    }
    finally {
        if ($null -eq $savedLocalAppData) {
            Remove-Item Env:LOCALAPPDATA -ErrorAction SilentlyContinue
        }
        else {
            $env:LOCALAPPDATA = $savedLocalAppData
        }
    }

    Write-Output 'Windows installer pure safety/trust tests passed.'
}
finally {
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}

# Exercise the complete installer with synthetic downloads and Task Scheduler.
# Real filesystem comparisons, locks, snapshots and rollback remain enabled.
& {
    . ([scriptblock]::Create(($ast.FindAll(
        { param($node) $node -is [System.Management.Automation.Language.FunctionDefinitionAst] },
        $true) | ForEach-Object { $_.Extent.Text }) -join "`n"))
    $fixtureRoot = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-reinstall-' + [Guid]::NewGuid().ToString('N'))
    $paths = [pscustomobject]@{
        InstallRoot = (Join-Path $fixtureRoot 'app'); DataRoot = (Join-Path $fixtureRoot 'data')
        ConfigRoot = (Join-Path $fixtureRoot 'config'); StateRoot = (Join-Path $fixtureRoot 'state')
        VersionsRoot = (Join-Path $fixtureRoot 'app/versions'); TaskPath = '\Skillhold\synthetic\'
        CurrentVersionPath = (Join-Path $fixtureRoot 'app/current-version')
        InstallMarkerPath = (Join-Path $fixtureRoot 'app/.skillhold-owned')
    }
    $Version = '0.7.0-dev.synthetic'
    $Origin = 'https://releases.example.test/development'
    $AllowDevelopment = $true
    $AllowHttp = $false
    $NoStart = $true
    $script:testRelease = $Version
    $script:testArtifactHash = '1' * 64
    $script:testPackageBytes = 'synthetic first package'
    $script:testKey = 'synthetic trusted key'
    $script:testStops = 0
    $script:testSnapshots = 0
    $script:testRegistrations = 0
    $script:testStarts = 0
    $script:testFailRegistration = $false
    $snapshotFunction = ${function:Save-SkillholdDevelopmentUpdaterState}
    function Assert-SkillholdInstallRootOwnership { param($Paths) }
    function Get-SkillholdPublicKey { return $script:testKey }
    function Get-SkillholdCurrentVersion { param($Paths) return $script:testRelease }
    function Set-SkillholdCurrentVersion { param($Paths, $Version) $script:testRelease = $Version }
    function Protect-SkillholdDirectory { param($Path) New-Item -ItemType Directory -Path $Path -Force | Out-Null }
    function Invoke-SkillholdDownload { param($Uri, $Destination, $MaximumBytes) [IO.File]::WriteAllText($Destination, 'synthetic download') }
    function Assert-SkillholdManifest {
        param($ManifestBytes, $SignatureText, $PublicKey, $AllowDevelopmentManifest)
        return [pscustomobject]@{ version = $Version; trust = 'development'; artifacts = @(
            [pscustomobject]@{ component = 'client'; platform = 'windows'; architecture = 'x64'
                fileName = 'synthetic.zip'; sha256 = $script:testArtifactHash; sizeBytes = 18 }) }
    }
    function Assert-SkillholdArtifact { param($Path, $Artifact) }
    function Expand-SkillholdWindowsArtifact {
        param($ArchivePath, $Destination)
        New-Item -ItemType Directory -Path (Join-Path $Destination 'bin/updater') -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $Destination 'bin/Skillhold.Agent.exe'), $script:testPackageBytes)
        [IO.File]::WriteAllText((Join-Path $Destination 'bin/Skillhold.Tray.exe'), 'synthetic tray')
        [IO.File]::WriteAllText((Join-Path $Destination 'bin/updater/Skillhold.Updater.exe'), $script:testPackageBytes)
        [IO.File]::WriteAllText((Join-Path $Destination 'bin/updater/helper-sidecar.json'), 'synthetic sidecar')
    }
    function Stop-SkillholdUpdaterTask { param($Paths) $script:testStops++ }
    function Stop-SkillholdTasks { param($Paths, [switch]$PreserveRegistration) $script:testStops++ }
    function Get-ScheduledTask { param($TaskPath, $TaskName, $ErrorAction) return $null }
    function Remove-SkillholdUpdaterTask { param($Paths) }
    function Save-SkillholdDevelopmentUpdaterState {
        param($Paths, $BackupRoot)
        foreach ($name in @('updater.lock', 'background-service.lock')) {
            Assert-Throws {
                $unexpected = [IO.FileStream]::new((Join-Path $Paths.StateRoot $name), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
                $unexpected.Dispose()
            } 'Snapshot ran without holding both state locks.'
        }
        $script:testSnapshots++
        & $snapshotFunction -Paths $Paths -BackupRoot $BackupRoot
    }
    function Register-SkillholdTasks {
        param($Paths, $Version)
        $script:testRegistrations++
        if ($script:testFailRegistration) {
            $script:testFailRegistration = $false
            throw 'Synthetic lifecycle registration failure.'
        }
    }
    function Register-SkillholdUpdaterTask { param($Paths) $script:testRegistrations++ }
    function Start-SkillholdTasks { param($Paths) $script:testStarts++ }
    try {
        New-Item -ItemType Directory -Path $paths.ConfigRoot -Force | Out-Null
        New-Item -ItemType Directory -Path $paths.StateRoot -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $paths.ConfigRoot 'device.json'), 'synthetic credential preserved')
        $versionRoot = Join-Path $paths.VersionsRoot $Version
        Expand-SkillholdWindowsArtifact -ArchivePath unused -Destination $versionRoot
        [IO.File]::WriteAllText((Join-Path $versionRoot '.skillhold-artifact-sha256'), $script:testArtifactHash)
        Write-SkillholdReleaseFileTree -Root $versionRoot -ArtifactSha256 $script:testArtifactHash -Trust development
        $stable = Join-Path $paths.InstallRoot 'updater'
        New-Item -ItemType Directory -Path $stable -Force | Out-Null
        Copy-Item -Path (Join-Path $versionRoot 'bin/updater/*') -Destination $stable -Recurse
        [IO.File]::WriteAllText((Join-Path $paths.ConfigRoot 'release-public-key.pem'), $script:testKey)
        $originalConfig = Get-SkillholdUpdateConfigText -Paths $paths -ReleaseOrigin $Origin -ReleaseVersion $Version
        [IO.File]::WriteAllText((Join-Path $paths.ConfigRoot 'update-config.json'), $originalConfig)
        $treePath = Join-Path $versionRoot '.skillhold-release-files.json'
        $treeTimestamp = (Get-Item -LiteralPath $treePath -Force).LastWriteTimeUtc
        # A live background agent holds its lock: an unchanged reinstall can run.
        $backgroundLock = [IO.FileStream]::new((Join-Path $paths.StateRoot 'background-service.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        try {
            Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null
            Assert-True ($script:testStops -eq 0 -and $script:testSnapshots -eq 0) 'Unchanged reinstall stopped processes or made a rollback snapshot.'
            Assert-True ($script:testRegistrations -eq 2 -and $script:testStarts -eq 0) 'Unchanged reinstall skipped registration or ignored NoStart.'
            Assert-True ((Get-Item -LiteralPath $treePath -Force).LastWriteTimeUtc -eq $treeTimestamp) 'Unchanged reinstall rewrote release metadata.'
            $NoStart = $false
            Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null
            Assert-True ($script:testStarts -eq 1) 'Unchanged reinstall skipped requested lifecycle startup.'
            $NoStart = $true
            # Sidecars participate in comparison and require the full mutation guard.
            [IO.File]::WriteAllText((Join-Path $stable 'helper-sidecar.json'), 'changed sidecar')
            Assert-Throws { Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null } 'Changed updater bypassed a live background lock.'
            Assert-True ($script:testSnapshots -eq 0) 'Changed updater snapshotted before acquiring all locks.'
            $probe = [IO.FileStream]::new((Join-Path $paths.StateRoot 'updater.lock'), [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
            $probe.Dispose()
        }
        finally { $backgroundLock.Dispose() }
        Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null
        Assert-True ($script:testSnapshots -eq 1) 'Updater repair skipped rollback protection.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $stable 'helper-sidecar.json') -Raw) -eq 'synthetic sidecar') 'Updater repair failed to restore its sidecar.'
        # Trust/config changes also require the guarded repair path.
        $script:testKey = 'synthetic replacement key'
        Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null
        Assert-True ($script:testSnapshots -eq 2) 'Trust-key change bypassed rollback protection.'
        $Origin = 'https://releases.example.test/replacement'
        Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null
        Assert-True ($script:testSnapshots -eq 3) 'Release-origin change bypassed rollback protection.'
        # Changed archive bytes followed by late registration failure restore exact
        # updater/config/key bytes and the previous release selection.
        $priorConfig = [IO.File]::ReadAllText((Join-Path $paths.ConfigRoot 'update-config.json'))
        $script:testArtifactHash = '2' * 64
        $script:testPackageBytes = 'synthetic replacement package'
        $script:testFailRegistration = $true
        Assert-Throws { Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null } 'Late registration failure was ignored.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $versionRoot 'bin/Skillhold.Agent.exe') -Raw) -eq 'synthetic first package') 'Rollback failed to restore release files.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $stable 'Skillhold.Updater.exe') -Raw) -eq 'synthetic first package') 'Rollback failed to restore stable updater.'
        Assert-True ([IO.File]::ReadAllText((Join-Path $paths.ConfigRoot 'update-config.json')) -ceq $priorConfig) 'Rollback failed to restore config bytes.'
        Assert-True ([IO.File]::ReadAllText((Join-Path $paths.ConfigRoot 'release-public-key.pem')) -ceq $script:testKey) 'Rollback failed to restore trust bytes.'
        # Requests appearing before detection fail without stopping any process.
        $stopsBefore = $script:testStops
        [IO.File]::WriteAllText((Join-Path $paths.StateRoot 'update-request.json'), '{}')
        Assert-Throws { Install-SkillholdWindowsClient -Paths $paths -BaseOrigin $Origin -AllowDevelopmentManifest | Out-Null } 'Pending update request was ignored.'
        Assert-True ($script:testStops -eq $stopsBefore) 'Pending update request caused a process stop.'
        Assert-True ((Get-Content -LiteralPath (Join-Path $paths.ConfigRoot 'device.json') -Raw) -eq 'synthetic credential preserved') 'Reinstall changed enrollment.'
    }
    finally { Remove-Item -LiteralPath $fixtureRoot -Recurse -Force -ErrorAction SilentlyContinue }
}

Write-Output 'Windows installer unchanged reinstall and guarded repair/rollback tests passed.'
