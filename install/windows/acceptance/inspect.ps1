# Read-only inspection in the existing authenticated host PowerShell process.
[CmdletBinding()]
param([Parameter(Mandatory = $true)][guid]$RunId, [switch]$FreshSession)
$ErrorActionPreference = 'Stop'
$vmId = [guid]'3d705911-139f-44e1-909c-94f9786ec130'
# Include busy/disconnected retained sessions when looking for a credential.
$sessions = @(Get-PSSession | Where-Object {
    $_.Runspace.ConnectionInfo.GetType().FullName -eq 'System.Management.Automation.Runspaces.VMConnectionInfo' -and
    $_.Runspace.ConnectionInfo.VMGuid -eq $vmId
} | Sort-Object Id -Descending)
$record = [ordered]@{ schemaVersion = 1; runId = $RunId.ToString('D'); status = 'UNVERIFIED'; collectedUtc = [DateTime]::UtcNow.ToString('o') }
$step = 'session-selection'
try {
    $session = $null
    if ($FreshSession) {
        $credential = $null
        foreach ($candidate in $sessions) {
            if ($candidate.Runspace.ConnectionInfo.Credential -is [Management.Automation.PSCredential]) {
                $credential = $candidate.Runspace.ConnectionInfo.Credential
                break
            }
        }
        if ($null -eq $credential) {
            $record.status = 'NEEDS_HUMAN'
            $record.failureCode = 'retained-credential-unavailable'
        } else {
            # Connection/authentication is the existing human gate, outside the job deadline.
            $step = 'connection'
            try { $session = New-PSSession -VMId $vmId -Credential $credential }
            finally { $credential = $null }
        }
    } else {
        $session = $sessions | Where-Object { $_.State.ToString() -eq 'Opened' -and $_.Availability.ToString() -eq 'Available' } | Select-Object -First 1
        if ($null -eq $session) { $record.status = 'NEEDS_HUMAN'; $record.failureCode = 'available-session-unavailable' }
    }
    if ($null -ne $session) {
        $step = 'guest-invocation'
        $job = Invoke-Command -Session $session -AsJob -ArgumentList @($RunId.ToString('D')) -ScriptBlock {
            param($id)
            $ErrorActionPreference = 'Stop'
            [pscustomobject]@{ diagnosticStage = 'identity' }
            $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
            $taskName = 'SkillholdAcceptance-' + $sid
            [pscustomobject]@{ diagnosticStage = 'taskquery' }
            $task = Get-ScheduledTask -TaskName $taskName -ErrorAction SilentlyContinue
            [pscustomobject]@{ diagnosticStage = 'taskinfo' }
            $taskInfo = $(if ($task) { Get-ScheduledTaskInfo -TaskName $taskName } else { $null })
            $info = [ordered]@{
                taskPresent = $null -ne $task
                taskState = $(if ($task) { $task.State.ToString() } else { 'Absent' })
                taskLastResult = $(if ($taskInfo) { $taskInfo.LastTaskResult } else { $null })
                interactive = $(if ($task) { $task.Principal.LogonType.ToString() -eq 'Interactive' } else { $false })
                limited = $(if ($task) { $task.Principal.RunLevel.ToString() -eq 'Limited' } else { $false })
                workerProcesses = @(); files = @()
            }
            [pscustomobject]@{ diagnosticStage = 'processquery' }
            $info.workerProcesses = @(Get-CimInstance Win32_Process -Filter "Name='powershell.exe'" | Where-Object {
                $_.CommandLine -like '*C:\SkillholdAcceptance\guest\worker.ps1*' -or $_.CommandLine -like '*C:\SkillholdAcceptance\guest\native-smoke.ps1*'
            } | ForEach-Object { @{ processId = $_.ProcessId; sessionId = $_.SessionId } })
            [pscustomobject]@{ diagnosticStage = 'runfiles' }
            $root = 'C:\SkillholdAcceptance'
            $relative = @("queue\$id.json", "queue\$id.json.claimed", "queue\$id.json.claimed.rejected", "results\$id\started.json", "results\$id\child.json", "results\$id\result.json")
            foreach ($name in $relative) {
                $path = Join-Path $root $name
                $ancestor = Split-Path -Parent $path
                while ($ancestor -and $ancestor.Length -ge $root.Length) {
                    if ((Test-Path -LiteralPath $ancestor) -and ((Get-Item -LiteralPath $ancestor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe diagnostic ancestor.' }
                    $ancestor = Split-Path -Parent $ancestor
                }
                if (Test-Path -LiteralPath $path) {
                    $file = Get-Item -LiteralPath $path -Force
                    if ($file.PSIsContainer -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $file.Length -gt 32768) { throw 'Unsafe diagnostic file.' }
                    $entry = @{ name = $name; bytes = $file.Length; sha256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash }
                    $info.files += $entry
                }
            }
            [pscustomobject]@{ diagnosticStage = 'final' }
            [pscustomobject]$info
        }
        $completed = $null -ne (Wait-Job -Job $job -Timeout 15)
        # Never wait, stop or forcibly remove an unfinished remoting job.
        $receiveErrors = @()
        $output = @(Receive-Job -Job $job -Keep -ErrorAction SilentlyContinue -ErrorVariable receiveErrors)
        $step = 'parse-output'
        $record.stages = @($output | Where-Object {
            $_.PSObject.Properties['diagnosticStage'] -and $_.diagnosticStage -cin @('identity','taskquery','taskinfo','processquery','runfiles','final')
        } | ForEach-Object { [string]$_.diagnosticStage })
        $record.jobState = $(if ($job.State.ToString() -in @('Completed','Failed','Stopped','Running','Disconnected','Blocked','NotStarted')) { $job.State.ToString() } else { 'Other' })
        $record.failureCategories = @($receiveErrors | ForEach-Object { $_.CategoryInfo.Category.ToString() } | Select-Object -Unique)
        $record.failureTypes = @($receiveErrors | ForEach-Object {
            if ($_.Exception -is [TimeoutException]) { 'timeout' }
            elseif ($_.Exception -is [Management.Automation.Remoting.PSRemotingTransportException]) { 'remoting' }
            else { 'powershell' }
        } | Select-Object -Unique)
        if (-not $completed) { $record.failureCode = 'transport-timeout' }
        $remote = @($output | Where-Object { $_.PSObject.Properties['taskPresent'] })
        if ($completed -and $job.State -eq 'Completed' -and $remote.Count -eq 1) {
            $remote = $remote[0]
            # Rebuild nested values too, dropping all remoting metadata.
            $record.inspection = [ordered]@{
                taskPresent = [bool]$remote.taskPresent; taskState = $(if ($remote.taskState -in @('Absent','Unknown','Disabled','Queued','Ready','Running')) { [string]$remote.taskState } else { 'Unknown' })
                taskLastResult = $(if ($null -ne $remote.taskLastResult) { [long]$remote.taskLastResult } else { $null })
                interactive = [bool]$remote.interactive; limited = [bool]$remote.limited
                workerProcesses = @($remote.workerProcesses | ForEach-Object { @{ processId = [uint32]$_.processId; sessionId = [uint32]$_.sessionId } })
                files = @($remote.files | Where-Object { $_.name -cin @("queue\$RunId.json", "queue\$RunId.json.claimed", "queue\$RunId.json.claimed.rejected", "results\$RunId\started.json", "results\$RunId\child.json", "results\$RunId\result.json") -and $_.sha256 -cmatch '^[A-Fa-f0-9]{64}$' } | ForEach-Object { @{ name = [string]$_.name; bytes = [long]$_.bytes; sha256 = [string]$_.sha256 } })
            }
        }
        if ($job.State -in @('Completed','Failed','Stopped')) { Remove-Job -Job $job -ErrorAction SilentlyContinue }
    }
} catch {
    $record.failureStage = $step
    $record.failureCode = $(if ($_.FullyQualifiedErrorId -like 'PropertyNotFoundStrict*') { 'strict-property-access' } else { 'inspection-exception' })
    $record.failureCategory = $_.CategoryInfo.Category.ToString()
    $record.failureType = $(if ($_.Exception -is [Management.Automation.Remoting.PSRemotingTransportException]) { 'remoting' } else { 'powershell' })
}
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance'))
$path = Join-Path $root ('diagnostic-' + [guid]::NewGuid().ToString('D') + '.json')
$record.reportPath = $path
$json = $record | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($path, $json)
$json
