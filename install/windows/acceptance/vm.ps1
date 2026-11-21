# Host-only Hyper-V preparation. Never elevates, reboots, installs Windows or deletes state.
[CmdletBinding()]
param(
    [ValidateSet('Inventory', 'Create', 'Start', 'Checkpoint', 'Restore')][string]$Action = 'Inventory',
    [string]$VMName = 'Skillhold-PR24-W11',
    [string]$VMRoot = 'D:\SkillholdAcceptance\VMs',
    [string]$IsoPath,
    [string]$SwitchName,
    [ValidateSet('clean-windows', 'automation-ready-product-absent', 'enrolled-version-a')][string]$CheckpointName,
    [switch]$LicenseConfirmed,
    [switch]$DiscardGuestChanges,
    [string]$BaselineReportPath,
    [string]$ReportPath
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
$elevated = $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
function Save-Report($Report) {
    $json = $Report | ConvertTo-Json -Depth 8
    if ($ReportPath) {
        if (Test-Path -LiteralPath $ReportPath) { throw 'Report already exists. Choose a new filename.' }
        $parent = Split-Path -Parent ([IO.Path]::GetFullPath($ReportPath))
        $null = New-Item -ItemType Directory -Path $parent -Force
        [IO.File]::WriteAllText([IO.Path]::GetFullPath($ReportPath), $json)
    }
    $json
}
if ($Action -eq 'Inventory') {
    $os = Get-CimInstance Win32_OperatingSystem
    $computer = Get-CimInstance Win32_ComputerSystem
    $report = [ordered]@{
        schemaVersion = 1; collectedUtc = [DateTime]::UtcNow.ToString('o')
        status = 'UNVERIFIED'; elevated = $elevated
        os = @{ caption = $os.Caption; version = $os.Version; build = $os.BuildNumber; lastBoot = $os.LastBootUpTime.ToUniversalTime().ToString('o') }
        resources = @{ logicalProcessors = $computer.NumberOfLogicalProcessors; totalMemoryBytes = $computer.TotalPhysicalMemory; freeMemoryBytes = [long]$os.FreePhysicalMemory * 1KB }
        hypervisorPresent = $computer.HypervisorPresent
        services = @(Get-Service vmms, vmcompute -ErrorAction SilentlyContinue | ForEach-Object { @{ name = $_.Name; status = $_.Status.ToString() } })
        volumes = @(Get-Volume | Where-Object DriveLetter | ForEach-Object { @{ drive = [string]$_.DriveLetter; freeBytes = $_.SizeRemaining; type = $_.DriveType.ToString() } })
        features = @(); vms = @(); switches = @(); inventoryComplete = $false
        reason = 'Elevated Hyper-V inventory is required. No VM creation is safe until it succeeds.'
    }
    if ($elevated) {
        Import-Module Hyper-V
        foreach ($name in @('Microsoft-Hyper-V-All', 'Microsoft-Hyper-V-Hypervisor', 'Microsoft-Hyper-V-Services')) {
            $feature = Get-WindowsOptionalFeature -Online -FeatureName $name
            $report.features += @{ name = $name; state = $feature.State.ToString() }
        }
        $report.vms = @(Get-VM | ForEach-Object {
            $vm = $_
            $firmware = $(if ($vm.Generation -eq 2) { Get-VMFirmware -VM $vm } else { $null })
            $security = $(if ($vm.Generation -eq 2) { Get-VMSecurity -VM $vm } else { $null })
            @{ name = $vm.Name; id = $vm.Id.ToString(); state = $vm.State.ToString(); generation = $vm.Generation; path = $vm.Path
                memoryStartupBytes = $vm.MemoryStartup; processors = $vm.ProcessorCount
                secureBoot = $(if ($firmware) { $firmware.SecureBoot.ToString() } else { 'Unavailable' })
                tpmEnabled = $(if ($security) { $security.TpmEnabled } else { $false })
                automaticCheckpointsEnabled = $vm.AutomaticCheckpointsEnabled
                networkSwitches = @(Get-VMNetworkAdapter -VM $vm | Select-Object -ExpandProperty SwitchName)
                disks = @(Get-VMHardDiskDrive -VM $vm | Select-Object -ExpandProperty Path)
                dvd = @(Get-VMDvdDrive -VM $vm | Select-Object -ExpandProperty Path)
                checkpoints = @(Get-VMSnapshot -VM $vm | ForEach-Object { @{ name = $_.Name; id = $_.Id.ToString() } }) }
        })
        $report.switches = @(Get-VMSwitch | ForEach-Object { @{ name = $_.Name; type = $_.SwitchType.ToString() } })
        $report.inventoryComplete = $true
        $report.status = 'PASS'
        $report.reason = 'Inventory completed. This does not validate an OS license, guest or desktop.'
    } else { $report.status = 'NEEDS_HUMAN' }
    Save-Report $report
    return
}
if (-not $elevated) { throw 'Open an elevated Windows PowerShell host session. This script never elevates itself.' }
if ($ReportPath -and (Test-Path -LiteralPath $ReportPath)) { throw 'Report already exists. Choose a new filename before changing VM state.' }
Import-Module Hyper-V
# Enumerate first. Access denial must never be interpreted as an empty inventory.
$allVMs = @(Get-VM)
$matches = @($allVMs | Where-Object Name -eq $VMName)
if ($Action -eq 'Create') {
    if ($matches.Count) { throw 'VM already exists. Inspect it; this script never replaces or reconfigures existing VMs.' }
    if (-not $LicenseConfirmed) { throw 'Confirm legitimate media and guest license/evaluation rights with -LicenseConfirmed.' }
    if (-not $IsoPath -or -not (Test-Path -LiteralPath $IsoPath -PathType Leaf) -or [IO.Path]::GetExtension($IsoPath) -ine '.iso') { throw 'An existing legitimate Windows x64 ISO is required.' }
    $IsoPath = (Resolve-Path -LiteralPath $IsoPath).Path
    $VMRoot = [IO.Path]::GetFullPath($VMRoot)
    $target = Join-Path $VMRoot $VMName
    if ($VMName -notmatch '^[a-zA-Z0-9][a-zA-Z0-9-]{0,62}$') { throw 'Use a simple VM name with letters, numbers and hyphens.' }
    if (Test-Path -LiteralPath $target) { throw 'VM directory already exists. Preserve it and choose another name.' }
    if (@($allVMs | Where-Object { $_.Name -like '*Skillhold*' }).Count) { throw 'An existing Skillhold VM needs operator review before creating another.' }
    $os = Get-CimInstance Win32_OperatingSystem
    $computer = Get-CimInstance Win32_ComputerSystem
    if (-not $computer.HypervisorPresent -or (Get-Service vmms).Status -ne 'Running') { throw 'Hyper-V is not ready. No host feature/boot changes were made.' }
    if ($computer.NumberOfLogicalProcessors -lt 8 -or [long]$os.FreePhysicalMemory * 1KB -lt 12GB) { throw 'Need 8 logical CPUs and 12 GiB free RAM to reserve 4 vCPU/8 GiB while leaving host headroom.' }
    $driveRoot = [IO.Path]::GetPathRoot($VMRoot)
    $drive = New-Object IO.DriveInfo($driveRoot)
    if ($drive.AvailableFreeSpace -lt 120GB) { throw 'Need 120 GiB free for an 80 GiB dynamic disk, checkpoints and evidence.' }
    if ($SwitchName) { $null = Get-VMSwitch -Name $SwitchName }
    # Omit SwitchName by default: PowerShell Direct and smoke need no network.
    $arguments = @{ Name = $VMName; Generation = 2; MemoryStartupBytes = 8GB; Path = $VMRoot; NewVHDPath = (Join-Path $target 'os.vhdx'); NewVHDSizeBytes = 80GB }
    if ($SwitchName) { $arguments.SwitchName = $SwitchName }
    $vm = New-VM @arguments
    Set-VM -VM $vm -ProcessorCount 4 -AutomaticCheckpointsEnabled $false -CheckpointType Standard -AutomaticStartAction Nothing -AutomaticStopAction ShutDown
    Set-VMMemory -VM $vm -DynamicMemoryEnabled $false
    Set-VMFirmware -VM $vm -EnableSecureBoot On -SecureBootTemplate MicrosoftWindows
    Set-VMKeyProtector -VM $vm -NewLocalKeyProtector
    Enable-VMTPM -VM $vm
    Add-VMDvdDrive -VM $vm -Path $IsoPath
    Set-VMFirmware -VM $vm -FirstBootDevice (Get-VMDvdDrive -VM $vm)
    Save-Report ([ordered]@{ schemaVersion = 1; status = 'NEEDS_HUMAN'; reason = 'VM created, left off. Install Windows and sign in manually through VMConnect.'; vmName = $VMName; vmId = $vm.Id.ToString(); vmPath = $target; isoPath = $IsoPath; isoSha256 = (Get-FileHash -LiteralPath $IsoPath -Algorithm SHA256).Hash; createdUtc = [DateTime]::UtcNow.ToString('o') })
    return
}
if ($matches.Count -ne 1) { throw 'Expected exactly one existing VM.' }
$vm = $matches[0]
switch ($Action) {
    'Start' { Start-VM -VM $vm; Write-Output 'VM started. Open vmconnect.exe localhost with the VM name; a human signs in.' }
    'Checkpoint' {
        if (-not $CheckpointName) { throw 'CheckpointName is required.' }
        if ($vm.State -ne 'Off') { throw 'Shut down Windows inside the guest first. Baseline checkpoints require an off VM.' }
        if (Get-VMSnapshot -VM $vm -Name $CheckpointName -ErrorAction SilentlyContinue) { throw 'Checkpoint already exists; never overwrite baseline evidence.' }
        if ($CheckpointName -eq 'enrolled-version-a') { throw 'Enrolled checkpoints require later actual acceptance fixtures and are outside this setup runner.' }
        if (-not $BaselineReportPath -or -not (Test-Path -LiteralPath $BaselineReportPath -PathType Leaf) -or (Get-Item -LiteralPath $BaselineReportPath).Length -gt 32768) { throw 'A collected guest baseline report is required.' }
        $baseline = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $BaselineReportPath).Path) | ConvertFrom-Json
        if ($baseline.schemaVersion -ne 1 -or $baseline.vmGuid -ine $vm.Id.ToString('D') -or
            $baseline.baseline.phase -cne $CheckpointName -or $baseline.baseline.status -cne 'PASS' -or
            $baseline.baseline.baselineReady -isnot [bool] -or -not $baseline.baseline.baselineReady) { throw 'Baseline report does not establish the requested VM/checkpoint phase.' }
        Checkpoint-VM -VM $vm -SnapshotName $CheckpointName
        Save-Report @{ schemaVersion = 1; status = 'PASS'; vmName = $VMName; vmGuid = $vm.Id.ToString('D'); checkpoint = $CheckpointName; baselineSha256 = (Get-FileHash -LiteralPath $BaselineReportPath -Algorithm SHA256).Hash; createdUtc = [DateTime]::UtcNow.ToString('o') }
    }
    'Restore' {
        if (-not $CheckpointName -or -not $DiscardGuestChanges) { throw 'Restore discards later guest changes. Export evidence, then specify CheckpointName and DiscardGuestChanges.' }
        if ($vm.State -ne 'Off') { throw 'Shut down the guest first. Restore never powers off an active desktop.' }
        $snapshot = @(Get-VMSnapshot -VM $vm -Name $CheckpointName)
        if ($snapshot.Count -ne 1) { throw 'Expected exactly one named checkpoint.' }
        Restore-VMSnapshot -VMSnapshot $snapshot[0] -Confirm:$false
        Write-Output 'Checkpoint restored. Guest remains off; start it and sign in manually.'
    }
}
