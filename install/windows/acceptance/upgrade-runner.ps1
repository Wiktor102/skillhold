# Run only in the host process holding the existing authenticated Direct session.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][guid]$PreviousRunId,
    [string]$BeforeManifestPath = (Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance/bundle-before-native-fix.json')
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$exchange = {
    param($Mode, $Hashes, $PreviousId)
    Set-StrictMode -Version Latest
    $ErrorActionPreference = 'Stop'
    function Invoke-RunnerUpgrade {
        param($Mode, $Hashes, $PreviousId,
            [string]$Root = 'C:\SkillholdAcceptance',
            [string]$Sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
        $stage = 'preflight'
        $archive = $null
        function Assert-Safe($Path, [bool]$Directory) {
            $item = Get-Item -LiteralPath $Path -Force
            if ($item.PSIsContainer -ne $Directory -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe path.' }
        }
        function Assert-Bundle {
            $items = @(Get-ChildItem -LiteralPath "$Root\guest" -Force)
            if ($items.Count -ne 6) { throw 'Unexpected bundle entries.' }
            foreach ($file in $Hashes) {
                $path = Join-Path "$Root\guest" $file.name
                Assert-Safe $path $false
                if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $file.sha256) { throw 'Bundle differs.' }
            }
        }
        function Assert-Idle {
            if (@(Get-ChildItem -LiteralPath "$Root\queue" -Force | Where-Object { $_.Name -match '\.(json|claimed)$' }).Count) { throw 'Queue is not empty.' }
            if (@(Get-CimInstance Win32_Process | Where-Object { $_.CommandLine -and $_.CommandLine -match '(?i)native-smoke\.ps1' }).Count) { throw 'Native child active.' }
        }
        function Get-ExpectedTask {
            $tasks = @(Get-ScheduledTask -TaskName ("SkillholdAcceptance-" + $Sid) -TaskPath '\')
            $arguments = '-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File "' + "$Root\guest\worker.ps1" + '"'
            if ($tasks.Count -ne 1) { throw 'Task count differs.' }
            $principalId = [string]$tasks[0].Principal.UserId
            $principalSid = $(if ($principalId -match '^S-1-') { [Security.Principal.SecurityIdentifier]::new($principalId).Value }
                else { [Security.Principal.NTAccount]::new($principalId).Translate([Security.Principal.SecurityIdentifier]).Value })
            if (@($tasks[0].Actions).Count -ne 1 -or
                $tasks[0].Actions[0].Execute -ine "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -or
                $tasks[0].Actions[0].Arguments -cne $arguments -or
                $principalSid -cne $Sid -or
                $tasks[0].Principal.LogonType.ToString() -cne 'Interactive' -or
                $tasks[0].Principal.RunLevel.ToString() -cne 'Limited') { throw 'Task differs.' }
            $tasks[0]
        }
        try {
            $stage = 'path-guards'
            # Check every ancestor, including the volume root, before any mutation.
            $parent = [IO.Path]::GetFullPath($Root)
            while ($parent) {
                Assert-Safe $parent $true
                $parent = [IO.Path]::GetDirectoryName($parent)
            }
            foreach ($path in @("$Root\guest", "$Root\queue", "$Root\results", "$Root\results\$PreviousId")) { Assert-Safe $path $true }
            Assert-Safe "$Root\owner.json" $false
            $stage = 'owner-preflight'
            $owner = Get-Content -LiteralPath "$Root\owner.json" -Raw | ConvertFrom-Json
            if ($owner.schemaVersion -ne 1 -or $owner.guestUserSid -cne $Sid) { throw 'Owner differs.' }
            $stage = 'bundle-hashes'
            Assert-Bundle
            $stage = 'previous-result'
            Assert-Safe "$Root\results\$PreviousId\result.json" $false
            $previous = Get-Content -LiteralPath "$Root\results\$PreviousId\result.json" -Raw | ConvertFrom-Json
            if ($previous.schemaVersion -ne 1 -or $previous.runId -cne $PreviousId -or $previous.scenario -cne 'native-smoke' -or $previous.status -cne 'FAIL') { throw 'Previous failure differs.' }
            $stage = 'idle-preflight'
            Assert-Idle
            $stage = 'task-identity'
            $task = Get-ExpectedTask
            if ($Mode -ceq 'start') {
                $stage = 'restart'
                Start-ScheduledTask -TaskName ("SkillholdAcceptance-" + $Sid) -TaskPath '\'
                return [pscustomobject]@{ status = 'PASS'; archive = $null; sid = $Sid; failureStage = $null; failureCategory = $null }
            }
            if ($Mode -cne 'archive') { throw 'Invalid mode.' }
            if (Test-Path -LiteralPath "$Root\bundles") { Assert-Safe "$Root\bundles" $true }
            $stage = 'stop-idle-worker'
            Stop-ScheduledTask -TaskName ("SkillholdAcceptance-" + $Sid) -TaskPath '\'
            $watch = [Diagnostics.Stopwatch]::StartNew()
            do {
                $task = Get-ExpectedTask
                $workers = @(Get-CimInstance Win32_Process | Where-Object {
                    $_.CommandLine -and $_.CommandLine.IndexOf("$Root\guest\worker.ps1", [StringComparison]::OrdinalIgnoreCase) -ge 0
                })
                if ($task.State.ToString() -cne 'Running' -and $workers.Count -eq 0) { break }
                if ($watch.Elapsed.TotalSeconds -ge 8) { throw 'Worker stop deadline.' }
                Start-Sleep -Milliseconds 100
            } while ($true)
            Assert-Idle
            Assert-Bundle
            $stage = 'archive'
            $source = [IO.Path]::GetFullPath("$Root\guest")
            if ($source -cne ($Root + '\guest')) { throw 'Source differs.' }
            $bundles = [IO.Path]::GetFullPath("$Root\bundles")
            $relative = 'bundles\archive-' + [guid]::NewGuid().ToString('D')
            $destination = [IO.Path]::GetFullPath((Join-Path $Root $relative))
            if (-not $destination.StartsWith($bundles + '\', [StringComparison]::Ordinal) -or (Test-Path -LiteralPath $destination)) { throw 'Unsafe destination.' }
            if (-not (Test-Path -LiteralPath $bundles)) {
                # New directory inherits the already private acceptance-root ACL.
                $null = New-Item -ItemType Directory -Path $bundles
            }
            Assert-Safe $bundles $true
            Assert-Safe $source $true
            [IO.Directory]::Move($source, $destination)
            $archive = $relative
            [pscustomobject]@{ status = 'PASS'; archive = $archive; sid = $Sid; failureStage = $null; failureCategory = $null }
        } catch {
            [pscustomobject]@{ status = 'UNVERIFIED'; archive = $archive; sid = $Sid; failureStage = $stage; failureCategory = $_.CategoryInfo.Category.ToString(); failureLine = [int]$_.InvocationInfo.ScriptLineNumber }
        }
    }
    Invoke-RunnerUpgrade $Mode $Hashes $PreviousId
}
$record = [ordered]@{ schemaVersion = 1; previousRunId = $PreviousRunId.ToString('D'); status = 'UNVERIFIED'; archive = $null; staging = $null; smoke = $null; baseline = $null; failureStage = $null; failureCategory = $null }
$step = 'host-preflight'
try {
    if ($PreviousRunId -eq [guid]::Empty) { throw 'Empty previous ID.' }
    $names = @('common.ps1','worker.ps1','native-smoke.ps1','bootstrap.ps1','baseline.ps1','README.md')
    $manifest = Get-Content -LiteralPath $BeforeManifestPath -Raw | ConvertFrom-Json
    if (($manifest.schemaVersion -isnot [int] -and $manifest.schemaVersion -isnot [long]) -or $manifest.schemaVersion -ne 1 -or $manifest.verifiedGuestByRun -cne $record.previousRunId -or @($manifest.files).Count -ne 6) { throw 'Invalid before manifest.' }
    if (@($manifest.files.name | Select-Object -Unique).Count -ne 6) { throw 'Duplicate manifest entries.' }
    foreach ($file in $manifest.files) {
        if ($file.name -isnot [string] -or $file.name -cnotin $names -or $file.sha256 -isnot [string] -or $file.sha256 -cnotmatch '^[a-fA-F0-9]{64}$') { throw 'Invalid manifest file.' }
    }
    $runs = Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance/runs'
    $request = Get-Content -LiteralPath (Join-Path $runs "$PreviousRunId/request.json") -Raw | ConvertFrom-Json
    $previous = Get-Content -LiteralPath (Join-Path $runs "$PreviousRunId/result.json") -Raw | ConvertFrom-Json
    $requestBody = $request.requestJson | ConvertFrom-Json
    if ($request.schemaVersion -ne 1 -or $request.vmGuid -cne '3d705911-139f-44e1-909c-94f9786ec130' -or
        $requestBody.runId -cne $record.previousRunId -or $requestBody.scenario -cne 'native-smoke' -or
        $previous.schemaVersion -ne 1 -or $previous.runId -cne $record.previousRunId -or $previous.scenario -cne 'native-smoke' -or $previous.status -cne 'FAIL') { throw 'Previous host evidence differs.' }
    $newHashes = @(foreach ($name in $names) { @{ name = $name; sha256 = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot "guest/$name") -Algorithm SHA256).Hash } })
    $step = 'session-selection'
    $sessions = @(Get-PSSession | Where-Object {
        $_.Runspace.ConnectionInfo.GetType().FullName -ceq 'System.Management.Automation.Runspaces.VMConnectionInfo' -and
        $_.Runspace.ConnectionInfo.VMGuid -eq [guid]'3d705911-139f-44e1-909c-94f9786ec130' -and
        $_.State.ToString() -ceq 'Opened' -and $_.Availability.ToString() -ceq 'Available'
    } | Sort-Object Id -Descending | Select-Object -First 1)
    if ($sessions.Count -ne 1) { throw 'Caller session unavailable.' }
    $session = $sessions[0]
    $module = Import-Module (Join-Path $PSScriptRoot 'host.psm1') -Force -PassThru
    $step = 'archive'
    $result = @(& $module { param($s,$b,$h,$id) Invoke-GuestExchange $s $b @('archive',$h,$id) 25 } $session $exchange $manifest.files $record.previousRunId)
    if ($result.Count -ne 1) { throw 'Invalid archive response.' }
    $result = $result[0]
    if ($result.PSObject.Properties['failureStage'] -and $result.failureStage) {
        $record['guestFailure'] = @{ stage = $result.failureStage; category = $result.failureCategory; line = $result.failureLine }
    }
    if ($result.archive -is [string] -and $result.archive -cmatch '^bundles\\archive-[0-9a-f-]{36}$') { $record.archive = $result.archive }
    if ($result.status -cne 'PASS' -or $result.archive -cnotmatch '^bundles\\archive-[0-9a-f-]{36}$' -or $result.sid -cnotmatch '^S-1-5-21-\d+-\d+-\d+-\d+$') { throw 'Archive unverified.' }
    $record.archive = $result.archive
    $step = 'staging'
    $record.staging = Initialize-SkillholdGuest -Session $session -GuestUserSid $result.sid
    if ($record.staging.status -cne 'NEEDS_HUMAN') { throw 'Staging unverified.' }
    $step = 'restart'
    $started = @(& $module { param($s,$b,$h,$id) Invoke-GuestExchange $s $b @('start',$h,$id) 25 } $session $exchange $newHashes $record.previousRunId)
    if ($started.Count -ne 1 -or $started[0].status -cne 'PASS') { throw 'Restart unverified.' }
    $step = 'new-smoke'
    # The module creates an intentional fresh GUID and immutable request.
    $record.smoke = Invoke-SkillholdScenario -Session $session
    $record.status = $record.smoke.status
    if ($record.status -ceq 'PASS') {
        $step = 'baseline'
        $record.baseline = Get-SkillholdBaseline -Session $session -Phase automation-ready-product-absent
        $record.status = $record.baseline.status
    }
} catch {
    $record.status = 'UNVERIFIED'
    $record.failureStage = $step
    $record.failureCategory = 'upgrade-runner'
}
$reportRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance'))
$null = New-Item -ItemType Directory -Path $reportRoot -Force
$path = Join-Path $reportRoot ('upgrade-runner-' + [guid]::NewGuid().ToString('D') + '.json')
$record['reportPath'] = $path
$json = $record | ConvertTo-Json -Depth 10
$stream = [IO.File]::Open($path, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None)
try { $bytes = [Text.Encoding]::UTF8.GetBytes($json); $stream.Write($bytes, 0, $bytes.Length) } finally { $stream.Dispose() }
$json
