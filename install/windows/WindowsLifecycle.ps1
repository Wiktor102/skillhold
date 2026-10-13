Set-StrictMode -Version Latest

$script:SkillholdBackgroundTaskName = 'BackgroundAgent'
$script:SkillholdTrayTaskName = 'Tray'

function Get-SkillholdCurrentUserSid {
    $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
    if ($null -eq $sid) {
        throw 'The current Windows user has no security identifier.'
    }
    return $sid.Value
}

function Get-SkillholdTaskPath {
    param([string]$UserSid = (Get-SkillholdCurrentUserSid))
    if ($UserSid -notmatch '^S-\d-\d+(-\d+)+$') {
        throw 'The current Windows user SID is invalid.'
    }
    return '\Skillhold\' + $UserSid + '\'
}

function Get-SkillholdWindowsPaths {
    [CmdletBinding()]
    param(
        [string]$InstallRoot = '',
        [string]$DataRoot = ''
    )

    if ([string]::IsNullOrWhiteSpace($InstallRoot)) {
        $InstallRoot = Join-Path $env:LOCALAPPDATA 'Skillhold\app'
    }
    if ([string]::IsNullOrWhiteSpace($DataRoot)) {
        $DataRoot = Join-Path $env:LOCALAPPDATA 'Skillhold'
    }

    $installRootFull = [IO.Path]::GetFullPath($InstallRoot)
    $dataRootFull = [IO.Path]::GetFullPath($DataRoot)
    $userSid = Get-SkillholdCurrentUserSid
    [pscustomobject]@{
        InstallRoot = $installRootFull
        VersionsRoot = Join-Path $installRootFull 'versions'
        CurrentVersionPath = Join-Path $installRootFull 'current.json'
        InstallMarkerPath = Join-Path $installRootFull '.skillhold-install-root'
        DataRoot = $dataRootFull
        ConfigRoot = Join-Path $dataRootFull 'config'
        StateRoot = Join-Path $dataRootFull 'state'
        SharedRoot = Join-Path $dataRootFull 'shared'
        TrayRoot = Join-Path $dataRootFull 'tray'
        DeploymentRegistryPath = Join-Path (Join-Path (Join-Path $dataRootFull 'state') 'deployments') 'deployments.json'
        UserSid = $userSid
        TaskPath = Get-SkillholdTaskPath -UserSid $userSid
    }
}

function Protect-SkillholdDirectory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    $fullPath = [IO.Path]::GetFullPath($Path)
    for ($current = $fullPath; $null -ne $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if (Test-Path -LiteralPath $current) {
            $item = Get-Item -LiteralPath $current -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "The Skillhold root or one of its ancestors is a reparse point: $current"
            }
        }
        if ([IO.Path]::GetPathRoot($current) -eq $current) {
            break
        }
    }
    New-Item -ItemType Directory -Path $fullPath -Force | Out-Null
    $acl = Get-Acl -LiteralPath $fullPath
    # Prevent another local account from inheriting access to the installation
    # and its device credential. Keep an explicit current-user rule so the
    # per-user Task Scheduler actions can continue to read the roots.
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($existingRule in @($acl.Access)) {
        $acl.RemoveAccessRule($existingRule) | Out-Null
    }
    $rule = New-Object -TypeName System.Security.AccessControl.FileSystemAccessRule -ArgumentList @(
        [Security.Principal.WindowsIdentity]::GetCurrent().User,
        [Security.AccessControl.FileSystemRights]::FullControl,
        ([Security.AccessControl.InheritanceFlags]::ContainerInherit -bor [Security.AccessControl.InheritanceFlags]::ObjectInherit),
        [Security.AccessControl.PropagationFlags]::None,
        [Security.AccessControl.AccessControlType]::Allow)
    $acl.SetAccessRule($rule)
    Set-Acl -LiteralPath $fullPath -AclObject $acl
}

function Assert-SkillholdInstallRootOwnership {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths
    )

    if (-not (Test-Path -LiteralPath $Paths.InstallRoot)) {
        return
    }
    $rootItem = Get-Item -LiteralPath $Paths.InstallRoot -Force -ErrorAction Stop
    if (($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'The requested install root is a reparse point; refusing to modify it.'
    }
    for ($current = [IO.Path]::GetFullPath($Paths.InstallRoot); $null -ne $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if (Test-Path -LiteralPath $current) {
            $ancestor = Get-Item -LiteralPath $current -Force
            if (($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw "The requested install root has a reparse-point ancestor: $current"
            }
        }
        if ([IO.Path]::GetPathRoot($current) -eq $current) {
            break
        }
    }
    $children = @(Get-ChildItem -LiteralPath $Paths.InstallRoot -Force -ErrorAction Stop)
    if ($children.Count -eq 0) {
        return
    }
    if (-not (Test-Path -LiteralPath $Paths.InstallMarkerPath -PathType Leaf)) {
        throw 'The requested install root is non-empty and has no Skillhold ownership marker; refusing to modify it.'
    }
    $markerItem = Get-Item -LiteralPath $Paths.InstallMarkerPath -Force -ErrorAction Stop
    if (($markerItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'The Skillhold ownership marker is a reparse point; refusing to trust it.'
    }
    $marker = (Get-Content -LiteralPath $Paths.InstallMarkerPath -Raw -ErrorAction Stop).Trim()
    if ($marker -ne 'Skillhold per-user application root v1') {
        throw 'The requested install root has an unrecognized ownership marker; refusing to modify it.'
    }
}

function Get-SkillholdCurrentVersion {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths
    )

    if (-not (Test-Path -LiteralPath $Paths.CurrentVersionPath -PathType Leaf)) {
        return $null
    }

    $currentItem = Get-Item -LiteralPath $Paths.CurrentVersionPath -Force -ErrorAction Stop
    if (($currentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'The current version pointer is a reparse point; refusing to trust it.'
    }

    try {
        $current = Get-Content -LiteralPath $Paths.CurrentVersionPath -Raw -ErrorAction Stop |
            ConvertFrom-Json -ErrorAction Stop
        if ($null -eq $current.version -or [string]::IsNullOrWhiteSpace([string]$current.version)) {
            throw 'The current version pointer does not contain a version.'
        }
        $version = [string]$current.version
        if ($version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+(?:-[A-Za-z0-9.-]+)?$') {
            throw 'The current version pointer contains an invalid version.'
        }
        return $version
    }
    catch {
        throw "The current version pointer is invalid: $($_.Exception.Message)"
    }
}

function Get-SkillholdReleaseFileTree {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Root
    )

    $rootFull = [IO.Path]::GetFullPath($Root)
    $rootItem = Get-Item -LiteralPath $rootFull -Force -ErrorAction Stop
    if (($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        throw 'The release tree root is a reparse point.'
    }
    $files = @()
    foreach ($item in @(Get-ChildItem -LiteralPath $rootFull -Recurse -Force)) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "The release tree contains a reparse point: $($item.FullName)"
        }
        if ($item.PSIsContainer) {
            continue
        }
        $relative = [IO.Path]::GetRelativePath($rootFull, $item.FullName)
        if ($relative -eq '.skillhold-artifact-sha256' -or $relative -eq '.skillhold-release-files.json') {
            continue
        }
        $files += [ordered]@{
            path = $relative.Replace([char]92, [char]47)
            sha256 = (Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash.ToLowerInvariant()
            sizeBytes = [int64]$item.Length
        }
    }
    return @($files | Sort-Object path)
}

function Write-SkillholdReleaseFileTree {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Root,
        [Parameter(Mandatory = $true)]
        [string]$ArtifactSha256,
        [ValidateSet('production', 'development')]
        [string]$Trust = 'production'
    )

    $metadataPath = Join-Path $Root '.skillhold-release-files.json'
    if (Test-Path -LiteralPath $metadataPath) {
        $metadataItem = Get-Item -LiteralPath $metadataPath -Force -ErrorAction Stop
        if (($metadataItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw 'The release file-tree metadata is a reparse point.'
        }
    }
    $metadata = [ordered]@{
        schemaVersion = 1
        artifactSha256 = $ArtifactSha256.ToLowerInvariant()
        trust = $Trust
        files = @(Get-SkillholdReleaseFileTree -Root $Root)
    }
    $temporary = "$metadataPath.tmp-$([Guid]::NewGuid().ToString('N'))"
    try {
        [IO.File]::WriteAllText(
            $temporary,
            ($metadata | ConvertTo-Json -Depth 8 -Compress) + [Environment]::NewLine,
            [Text.UTF8Encoding]::new($false))
        Move-Item -LiteralPath $temporary -Destination $metadataPath -Force
    }
    finally {
        if (Test-Path -LiteralPath $temporary) {
            Remove-Item -LiteralPath $temporary -Force
        }
    }
}

function Test-SkillholdStoredReleaseFileTree {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [string]$Root,
        [Parameter(Mandatory = $true)]
        [object]$Metadata
    )

    try {
        if ([int]$Metadata.schemaVersion -ne 1 -or
            [string]$Metadata.artifactSha256 -notmatch '^[a-f0-9]{64}$') {
            return $false
        }
        $expected = @($Metadata.files)
        $expectedByPath = @{}
        foreach ($entry in $expected) {
            $relative = [string]$entry.path
            if ([string]::IsNullOrWhiteSpace($relative) -or
                [IO.Path]::IsPathRooted($relative) -or
                $relative -match '(^|[\\/])\.\.([\\/]|$)' -or
                $relative -eq '.skillhold-artifact-sha256' -or
                $relative -eq '.skillhold-release-files.json' -or
                [string]$entry.sha256 -notmatch '^[a-f0-9]{64}$' -or
                [int64]$entry.sizeBytes -lt 0) {
                return $false
            }
            $key = $relative.Replace([char]92, [char]47)
            if ($expectedByPath.ContainsKey($key)) {
                return $false
            }
            $expectedByPath[$key] = $entry
        }
        $actual = @(Get-SkillholdReleaseFileTree -Root $Root)
        if ($actual.Count -ne $expectedByPath.Count) {
            return $false
        }
        foreach ($file in $actual) {
            $key = [string]$file.path
            if (-not $expectedByPath.ContainsKey($key)) {
                return $false
            }
            $expectedFile = $expectedByPath[$key]
            if ([int64]$file.sizeBytes -ne [int64]$expectedFile.sizeBytes -or
                -not [string]::Equals([string]$file.sha256, [string]$expectedFile.sha256, [StringComparison]::OrdinalIgnoreCase)) {
                return $false
            }
        }
        return $true
    }
    catch {
        return $false
    }
}

function Set-SkillholdCurrentVersion {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths,
        [Parameter(Mandatory = $true)]
        [string]$Version
    )

    New-Item -ItemType Directory -Path $Paths.InstallRoot -Force | Out-Null
    if (Test-Path -LiteralPath $Paths.CurrentVersionPath) {
        $currentItem = Get-Item -LiteralPath $Paths.CurrentVersionPath -Force -ErrorAction Stop
        if (($currentItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw 'The current version pointer is a reparse point; refusing to replace it.'
        }
    }
    $temporary = "$($Paths.CurrentVersionPath).tmp-$([Guid]::NewGuid().ToString('N'))"
    try {
        $json = [ordered]@{ version = $Version } | ConvertTo-Json -Compress
        [IO.File]::WriteAllText($temporary, $json + [Environment]::NewLine, [Text.UTF8Encoding]::new($false))
        Move-Item -LiteralPath $temporary -Destination $Paths.CurrentVersionPath -Force
    }
    finally {
        if (Test-Path -LiteralPath $temporary) {
            Remove-Item -LiteralPath $temporary -Force
        }
    }
}

function Ensure-SkillholdTaskFolder {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths
    )

    $service = New-Object -ComObject 'Schedule.Service'
    $service.Connect()
    $root = $service.GetFolder('\')
    try {
        $null = $root.GetFolder('Skillhold')
    }
    catch {
        $null = $root.CreateFolder('Skillhold', $null)
    }
    $skillhold = $root.GetFolder('Skillhold')
    try {
        $null = $skillhold.GetFolder($Paths.UserSid)
    }
    catch {
        $null = $skillhold.CreateFolder($Paths.UserSid, $null)
    }
}

function Get-SkillholdTask {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths,
        [Parameter(Mandatory = $true)]
        [ValidateSet('BackgroundAgent', 'Tray')]
        [string]$Name
    )

    try {
        return Get-ScheduledTask -TaskPath $Paths.TaskPath -TaskName $Name -ErrorAction Stop
    }
    catch [Microsoft.PowerShell.Cmdletization.Cim.CimJobException] {
        return $null
    }
    catch {
        if ($_.Exception.Message -match 'cannot find|not found|does not exist') {
            return $null
        }
        throw
    }
}

function Test-SkillholdTaskUserIdentity {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$UserId,
        [Parameter(Mandatory = $true)][string[]]$AllowedUserIds
    )

    if ([string]::IsNullOrWhiteSpace($UserId)) {
        return $false
    }
    if ($UserId -in $AllowedUserIds) {
        return $true
    }
    # Task Scheduler can export a local principal as an unqualified account
    # name. Resolve that name to its SID instead of trusting the name alone.
    try {
        $account = [Security.Principal.NTAccount]::new($UserId)
        $sid = $account.Translate([Security.Principal.SecurityIdentifier]).Value
        return $sid -in $AllowedUserIds
    }
    catch {
        return $false
    }
}

function Test-SkillholdTaskDefinitionOwnership {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)][string]$Definition,
        [Parameter(Mandatory = $true)][string[]]$AllowedUserIds
    )

    # XML uses schema enum values even when CIM properties stringify numerically.
    try {
        [xml]$definition = $Definition
        $namespaces = [Xml.XmlNamespaceManager]::new($definition.NameTable)
        $namespaces.AddNamespace('task', 'http://schemas.microsoft.com/windows/2004/02/mit/task')
        $principals = $definition.SelectNodes('/task:Task/task:Principals/task:Principal', $namespaces)
        $triggers = $definition.SelectNodes('/task:Task/task:Triggers/*', $namespaces)
        if ($principals.Count -ne 1 -or $triggers.Count -ne 1 -or
            $triggers[0].LocalName -ne 'LogonTrigger' -or
            $principals[0].RunLevel -ne 'LeastPrivilege' -or
            $principals[0].LogonType -ne 'InteractiveToken' -or
            -not (Test-SkillholdTaskUserIdentity -UserId ([string]$principals[0].UserId) -AllowedUserIds $AllowedUserIds) -or
            -not (Test-SkillholdTaskUserIdentity -UserId ([string]$triggers[0].UserId) -AllowedUserIds $AllowedUserIds)) {
            return $false
        }
    }
    catch {
        return $false
    }
    return $true
}

function Test-SkillholdTaskOwnership {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [object]$Task,
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths,
        [Parameter(Mandatory = $true)]
        [ValidateSet('BackgroundAgent', 'Tray')]
        [string]$Name
    )

    if ($Task.TaskPath -ne $Paths.TaskPath -or $Task.TaskName -ne $Name) {
        return $false
    }
    $principal = [string]$Task.Principal.UserId
    $currentName = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    if ([string]::IsNullOrWhiteSpace($principal) -or
        -not (Test-SkillholdTaskUserIdentity -UserId $principal -AllowedUserIds @($Paths.UserSid, $currentName))) {
        return $false
    }
    try {
        $definition = [string]($Task | Export-ScheduledTask -ErrorAction Stop)
        if (-not (Test-SkillholdTaskDefinitionOwnership -Definition $definition -AllowedUserIds @($Paths.UserSid, $currentName))) {
            return $false
        }
    }
    catch {
        return $false
    }
    $actions = @($Task.Actions)
    if ($actions.Count -ne 1) {
        return $false
    }
    $action = $actions[0]
    $actual = [IO.Path]::GetFullPath([string]$action.Execute)
    $root = [IO.Path]::GetFullPath($Paths.VersionsRoot).TrimEnd('\') + '\'
    if (-not $actual.StartsWith($root, [StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }
    if ($Name -eq 'BackgroundAgent' -and -not $actual.EndsWith('\bin\Skillhold.Agent.exe', [StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }
    if ($Name -eq 'Tray' -and
        -not $actual.EndsWith('\bin\Skillhold.Tray.exe', [StringComparison]::OrdinalIgnoreCase) -and
        -not $actual.EndsWith('\bin\tray\Skillhold.Tray.exe', [StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }
    $expectedArguments = if ($Name -eq 'BackgroundAgent') {
        'run --config-root "' + $Paths.ConfigRoot + '" --data-root "' + $Paths.DataRoot + '"'
    }
    else {
        $trayDirectory = [IO.Path]::GetDirectoryName($actual)
        $agentForTray = if ($actual.EndsWith('\bin\tray\Skillhold.Tray.exe', [StringComparison]::OrdinalIgnoreCase)) {
            [IO.Path]::GetFullPath((Join-Path $trayDirectory '..\Skillhold.Agent.exe'))
        }
        else {
            [IO.Path]::GetFullPath((Join-Path $trayDirectory 'Skillhold.Agent.exe'))
        }
        '--config-root "' + $Paths.ConfigRoot + '" --data-root "' + $Paths.DataRoot + '" --agent-path "' + $agentForTray + '"'
    }
    if (-not [string]::Equals([string]$action.Arguments, $expectedArguments, [StringComparison]::OrdinalIgnoreCase) -or
        -not [string]::Equals([IO.Path]::GetFullPath([string]$action.WorkingDirectory), [IO.Path]::GetDirectoryName($actual), [StringComparison]::OrdinalIgnoreCase)) {
        return $false
    }
    return $true
}

function Register-SkillholdTasks {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths,
        [Parameter(Mandatory = $true)]
        [string]$Version
    )

    $versionRoot = Join-Path $Paths.VersionsRoot $Version
    $agentPath = Join-Path $versionRoot 'bin\Skillhold.Agent.exe'
    $trayPath = Join-Path $versionRoot 'bin\Skillhold.Tray.exe'
    if (-not (Test-Path -LiteralPath $trayPath -PathType Leaf)) {
        $trayPath = Join-Path $versionRoot 'bin\tray\Skillhold.Tray.exe'
    }
    if (-not (Test-Path -LiteralPath $agentPath -PathType Leaf)) {
        throw 'The installed version does not contain bin\Skillhold.Agent.exe.'
    }
    if (-not (Test-Path -LiteralPath $trayPath -PathType Leaf)) {
        throw 'The installed version does not contain bin\Skillhold.Tray.exe (or the legacy bin\tray\Skillhold.Tray.exe layout).'
    }

    Ensure-SkillholdTaskFolder -Paths $Paths
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit (New-TimeSpan -Seconds 0)
    $agentArguments = 'run --config-root "' + $Paths.ConfigRoot + '" --data-root "' + $Paths.DataRoot + '"'
    $trayArguments = '--config-root "' + $Paths.ConfigRoot + '" --data-root "' + $Paths.DataRoot + '" --agent-path "' + $agentPath + '"'
    $agentAction = New-ScheduledTaskAction -Execute $agentPath -Argument $agentArguments -WorkingDirectory (Split-Path $agentPath)
    $trayAction = New-ScheduledTaskAction -Execute $trayPath -Argument $trayArguments -WorkingDirectory (Split-Path $trayPath)

    foreach ($name in @($script:SkillholdBackgroundTaskName, $script:SkillholdTrayTaskName)) {
        $existing = Get-SkillholdTask -Paths $Paths -Name $name
        if ($null -ne $existing -and -not (Test-SkillholdTaskOwnership -Task $existing -Paths $Paths -Name $name)) {
            throw "Refusing to overwrite an unrelated task at $($Paths.TaskPath)$name."
        }
    }
    $task = New-ScheduledTask -Action $agentAction -Principal $principal -Trigger $trigger -Settings $settings -Description 'Skillhold per-user background synchronization agent.'
    Register-ScheduledTask -TaskPath $Paths.TaskPath -TaskName $script:SkillholdBackgroundTaskName -InputObject $task -Force | Out-Null
    $trayTask = New-ScheduledTask -Action $trayAction -Principal $principal -Trigger $trigger -Settings $settings -Description 'Skillhold interactive notification tray.'
    Register-ScheduledTask -TaskPath $Paths.TaskPath -TaskName $script:SkillholdTrayTaskName -InputObject $trayTask -Force | Out-Null
}

function Start-SkillholdTasks {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths
    )

    foreach ($name in @($script:SkillholdBackgroundTaskName, $script:SkillholdTrayTaskName)) {
        $task = Get-SkillholdTask -Paths $Paths -Name $name
        if ($null -ne $task) {
            if (-not (Test-SkillholdTaskOwnership -Task $task -Name $name -Paths $Paths)) {
                throw "Refusing to start an unrelated task at $($Paths.TaskPath)$name."
            }
            Start-ScheduledTask -TaskPath $Paths.TaskPath -TaskName $name
        }
    }
}

function Stop-SkillholdTasks {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths,
        [switch]$PreserveRegistration
    )

    $results = @()
    $ownedNames = @()
    foreach ($name in @($script:SkillholdBackgroundTaskName, $script:SkillholdTrayTaskName)) {
        $task = Get-SkillholdTask -Paths $Paths -Name $name
        if ($null -eq $task) {
            continue
        }
        if (-not (Test-SkillholdTaskOwnership -Task $task -Name $name -Paths $Paths)) {
            $results += "Preserved unrelated task $($Paths.TaskPath)$name because its executable is not app-owned."
            continue
        }
        $ownedNames += $name
    }
    # Quiesce every owned task before removing any registration. A failed stop
    # aborts uninstall before it can remove links or installed binaries.
    foreach ($name in $ownedNames) {
        Stop-ScheduledTask -TaskPath $Paths.TaskPath -TaskName $name -ErrorAction Stop
    }
    if ($PreserveRegistration) { return $results }
    foreach ($name in $ownedNames) {
        Unregister-ScheduledTask -TaskPath $Paths.TaskPath -TaskName $name -Confirm:$false
        $results += "Removed app-owned task $($Paths.TaskPath)$name."
    }
    return $results
}

function Remove-SkillholdOwnedLinks {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths
    )

    if (-not (Test-Path -LiteralPath $Paths.DeploymentRegistryPath -PathType Leaf)) {
        return @('No deployment registry found; no coding-agent links were removed.')
    }
    try {
        $entries = Get-Content -LiteralPath $Paths.DeploymentRegistryPath -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
    }
    catch {
        return @('Preserved coding-agent links because the deployment registry could not be read safely.')
    }
    $results = @()
    foreach ($entry in @($entries)) {
        $path = [string]$entry.path
        $target = [string]$entry.sourceDirectory
        $mode = [string]$entry.mode
        if ($mode -ne 'Link' -and $mode -ne '0') {
            continue
        }
        if ([string]::IsNullOrWhiteSpace($path) -or [string]::IsNullOrWhiteSpace($target)) {
            $results += 'Preserved a link entry with a missing path or source directory.'
            continue
        }
        if (-not [IO.Path]::IsPathRooted($target)) {
            $results += "Preserved $path because its source directory is not an absolute path."
            continue
        }
        $item = Get-Item -LiteralPath $path -Force -ErrorAction SilentlyContinue
        if ($null -eq $item) {
            continue
        }
        if (($item.PSIsContainer -ne $true) -or
            (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0)) {
            $results += "Preserved $path because it is not an owned directory link."
            continue
        }
        $actualTarget = @($item.Target) | Select-Object -First 1
        if ([string]::IsNullOrWhiteSpace([string]$actualTarget)) {
            $results += "Preserved $path because its target changed."
            continue
        }
        $actualTargetPath = [string]$actualTarget
        if (-not [IO.Path]::IsPathRooted($actualTargetPath)) {
            $actualTargetPath = Join-Path ([IO.Path]::GetDirectoryName($item.FullName)) $actualTargetPath
        }
        if (-not [IO.Path]::GetFullPath($actualTargetPath).Equals([IO.Path]::GetFullPath($target), [StringComparison]::OrdinalIgnoreCase)) {
            $results += "Preserved $path because its target changed."
            continue
        }
        Remove-Item -LiteralPath $path -Force
        $results += "Removed app-owned link $path."
    }
    return $results
}

function Remove-SkillholdVersionedInstall {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory = $true)]
        [pscustomobject]$Paths
    )

    if (-not (Test-Path -LiteralPath $Paths.InstallRoot)) {
        return 'The install root is already absent. Config, state, shared skills and tray preferences were preserved.'
    }
    $rootItem = Get-Item -LiteralPath $Paths.InstallRoot -Force
    if (($rootItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        return 'Preserved the install root because it is a reparse point.'
    }
    for ($current = [IO.Path]::GetFullPath($Paths.InstallRoot); $null -ne $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if (Test-Path -LiteralPath $current) {
            $ancestor = Get-Item -LiteralPath $current -Force
            if (($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                return "Preserved the install root because an ancestor is a reparse point: $current"
            }
        }
        if ([IO.Path]::GetPathRoot($current) -eq $current) {
            break
        }
    }
    if (-not (Test-Path -LiteralPath $Paths.InstallMarkerPath -PathType Leaf)) {
        return 'Preserved the install root because its ownership marker is missing.'
    }
    $markerItem = Get-Item -LiteralPath $Paths.InstallMarkerPath -Force
    if (($markerItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
        return 'Preserved the install root because its ownership marker is a reparse point.'
    }
    $marker = Get-Content -LiteralPath $Paths.InstallMarkerPath -Raw
    if ($marker.Trim() -ne 'Skillhold per-user application root v1') {
        return 'Preserved the install root because its ownership marker is not recognized.'
    }
    $defaultRoot = [IO.Path]::GetFullPath((Join-Path $env:LOCALAPPDATA 'Skillhold\app')).TrimEnd('\')
    if ([IO.Path]::GetFullPath($Paths.InstallRoot).TrimEnd('\') -ne $defaultRoot) {
        return 'Preserved a custom install root; remove it manually after reviewing its contents.'
    }
    $removed = @()
    if (Test-Path -LiteralPath $Paths.VersionsRoot -PathType Container) {
        $versionsItem = Get-Item -LiteralPath $Paths.VersionsRoot -Force
        if (($versionsItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
            return 'Preserved the install root because its versions directory is a reparse point.'
        }
        foreach ($version in @(Get-ChildItem -LiteralPath $Paths.VersionsRoot -Force)) {
            if ($version.PSIsContainer -ne $true -or
                ($version.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                continue
            }
            $versionMarker = Join-Path $version.FullName '.skillhold-artifact-sha256'
            if (-not (Test-Path -LiteralPath $versionMarker -PathType Leaf)) {
                continue
            }
            $versionMarkerItem = Get-Item -LiteralPath $versionMarker -Force
            if (($versionMarkerItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                continue
            }
            $hash = (Get-Content -LiteralPath $versionMarker -Raw -ErrorAction SilentlyContinue).Trim()
            if ($hash -notmatch '^[a-f0-9]{64}$') {
                continue
            }
            $treeManifestPath = Join-Path $version.FullName '.skillhold-release-files.json'
            if (-not (Test-Path -LiteralPath $treeManifestPath -PathType Leaf)) {
                continue
            }
            $treeManifestItem = Get-Item -LiteralPath $treeManifestPath -Force
            if (($treeManifestItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) {
                continue
            }
            try {
                $treeManifest = Get-Content -LiteralPath $treeManifestPath -Raw -ErrorAction Stop | ConvertFrom-Json -ErrorAction Stop
            }
            catch {
                continue
            }
            if (-not [string]::Equals([string]$treeManifest.artifactSha256, $hash, [StringComparison]::OrdinalIgnoreCase) -or
                -not (Test-SkillholdStoredReleaseFileTree -Root $version.FullName -Metadata $treeManifest)) {
                continue
            }
            Remove-Item -LiteralPath $version.FullName -Recurse -Force
            $removed += $version.Name
        }
        if (@(Get-ChildItem -LiteralPath $Paths.VersionsRoot -Force).Count -eq 0) {
            Remove-Item -LiteralPath $Paths.VersionsRoot -Force
        }
    }
    foreach ($ownedFile in @($Paths.CurrentVersionPath)) {
        if (Test-Path -LiteralPath $ownedFile -PathType Leaf) {
            $item = Get-Item -LiteralPath $ownedFile -Force
            if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -eq 0) {
                Remove-Item -LiteralPath $ownedFile -Force
            }
        }
    }
    $remaining = @(Get-ChildItem -LiteralPath $Paths.InstallRoot -Force -ErrorAction SilentlyContinue)
    if ($remaining.Count -eq 1 -and $remaining[0].FullName -eq $Paths.InstallMarkerPath) {
        Remove-Item -LiteralPath $Paths.InstallMarkerPath -Force
        Remove-Item -LiteralPath $Paths.InstallRoot -Force
        $remaining = @()
    }
    if ($removed.Count -eq 0 -and $remaining.Count -ne 0) {
        return 'Preserved the marked install root because it contains no removable version directories and may contain unmanaged files.'
    }
    if ($remaining.Count -ne 0) {
        return "Removed app-owned version directories ($($removed -join ', ')); preserved unmanaged install-root entries. Config, state, shared skills and tray preferences were preserved."
    }
    return 'Removed the app-owned versioned binaries. Config, state, shared skills and tray preferences were preserved.'
}

function Test-SkillholdUpdaterTaskOwnership {
    param([object]$Task, [pscustomobject]$Paths)
    if ($null -eq $Task -or $Task.TaskPath -ne $Paths.TaskPath -or $Task.TaskName -ne 'Updater' -or @($Task.Actions).Count -ne 1) { return $false }
    $helper = Join-Path $Paths.InstallRoot 'updater\Skillhold.Updater.exe'
    $arguments = '--config-root "' + $Paths.ConfigRoot + '"'
    if ($Task.Actions[0].Execute -ne $helper -or $Task.Actions[0].Arguments -ne $arguments -or
        $Task.Actions[0].WorkingDirectory -ne (Split-Path $helper)) { return $false }
    $currentName = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    try {
        return Test-SkillholdTaskDefinitionOwnership -Definition ([string]($Task | Export-ScheduledTask -ErrorAction Stop)) -AllowedUserIds @($Paths.UserSid, $currentName)
    }
    catch { return $false }
}

function Register-SkillholdUpdaterTask {
    param([pscustomobject]$Paths)
    $helper = Join-Path $Paths.InstallRoot 'updater\Skillhold.Updater.exe'
    if (-not (Test-Path -LiteralPath $helper -PathType Leaf)) { return }
    $existing = Get-ScheduledTask -TaskPath $Paths.TaskPath -TaskName 'Updater' -ErrorAction SilentlyContinue
    if ($null -ne $existing -and -not (Test-SkillholdUpdaterTaskOwnership -Task $existing -Paths $Paths)) { throw 'Unrelated updater task exists.' }
    Ensure-SkillholdTaskFolder -Paths $Paths
    $user = [Security.Principal.WindowsIdentity]::GetCurrent().Name
    $principal = New-ScheduledTaskPrincipal -UserId $user -LogonType Interactive -RunLevel Limited
    $trigger = New-ScheduledTaskTrigger -AtLogOn -User $user
    $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -StartWhenAvailable -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -ExecutionTimeLimit (New-TimeSpan -Seconds 0)
    $action = New-ScheduledTaskAction -Execute $helper -Argument ('--config-root "' + $Paths.ConfigRoot + '"') -WorkingDirectory (Split-Path $helper)
    $task = New-ScheduledTask -Action $action -Principal $principal -Trigger $trigger -Settings $settings -Description 'Skillhold per-user update recovery helper.'
    Register-ScheduledTask -TaskPath $Paths.TaskPath -TaskName 'Updater' -InputObject $task -Force | Out-Null
}

function Remove-SkillholdUpdaterTask {
    param([pscustomobject]$Paths)
    $task = Get-ScheduledTask -TaskPath $Paths.TaskPath -TaskName 'Updater' -ErrorAction SilentlyContinue
    if ($null -eq $task) { return }
    if (-not (Test-SkillholdUpdaterTaskOwnership -Task $task -Paths $Paths)) { throw 'Refusing to remove unrelated updater task.' }
    Stop-ScheduledTask -TaskPath $Paths.TaskPath -TaskName 'Updater' -ErrorAction Stop
    Unregister-ScheduledTask -TaskPath $Paths.TaskPath -TaskName 'Updater' -Confirm:$false
}

function Stop-SkillholdUpdaterTask {
    param([pscustomobject]$Paths)
    $task = Get-ScheduledTask -TaskPath $Paths.TaskPath -TaskName 'Updater' -ErrorAction SilentlyContinue
    if ($null -eq $task) { return }
    if (-not (Test-SkillholdUpdaterTaskOwnership -Task $task -Paths $Paths)) { throw 'Refusing to stop unrelated updater task.' }
    Stop-ScheduledTask -TaskPath $Paths.TaskPath -TaskName 'Updater' -ErrorAction Stop
}
