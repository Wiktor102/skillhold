# File exchange only. The operator creates the PowerShell Direct session manually.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$script:EvidenceDefault = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance/runs'))
$script:BaselineEvidenceDefault = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance'))

function Get-DirectVM($Session) {
    if ($Session -isnot [System.Management.Automation.Runspaces.PSSession] -or
        $Session.Runspace.ConnectionInfo.GetType().FullName -cne 'System.Management.Automation.Runspaces.VMConnectionInfo') {
        throw 'A caller-owned PowerShell Direct PSSession is required.'
    }
    $vm = [guid]$Session.Runspace.ConnectionInfo.VMGuid
    if ($vm -eq [guid]::Empty) { throw 'PowerShell Direct session has no VM identity.' }
    return $vm.ToString('D')
}

function Invoke-GuestExchange($Session, [scriptblock]$Script, [array]$Arguments, [int]$Seconds) {
    $job = Invoke-Command -Session $Session -ScriptBlock $Script -ArgumentList $Arguments -AsJob
    try {
        if ($null -eq (Wait-Job -Job $job -Timeout $Seconds)) { throw [TimeoutException]::new('Guest transport deadline exceeded.') }
        if ($job.State -ne 'Completed') { throw 'Guest transport did not complete.' }
        Receive-Job -Job $job -ErrorAction Stop
    } finally {
        # Stop-Job and Remove-Job -Force can wait for disconnected transports.
        # Leave unfinished jobs owned by the caller's session; a late dispatch is
        # safe because its immutable checkpoint exists and Resume never resubmits.
        if ($job.State -in @('Completed', 'Failed', 'Stopped')) {
            Remove-Job -Job $job -ErrorAction SilentlyContinue
        }
    }
}

function Get-BytesHash([byte[]]$Bytes) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($Bytes))).Replace('-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Save-Immutable([string]$Path, [byte[]]$Bytes) {
    if (Test-Path -LiteralPath $Path) {
        if ((Get-BytesHash ([IO.File]::ReadAllBytes($Path))) -cne (Get-BytesHash $Bytes)) { throw 'Existing immutable evidence differs.' }
        return
    }
    $temp = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try { [IO.File]::WriteAllBytes($temp, $Bytes); [IO.File]::Move($temp, $Path) }
    finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
}

function Initialize-SkillholdGuest {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$Session,
        [Parameter(Mandatory = $true)][ValidatePattern('^S-1-5-21-\d+-\d+-\d+-\d+$')][string]$GuestUserSid)
    $null = Get-DirectVM $Session
    $bundle = @()
    foreach ($name in @('common.ps1', 'worker.ps1', 'native-smoke.ps1', 'bootstrap.ps1', 'baseline.ps1', 'README.md')) {
        $bytes = [IO.File]::ReadAllBytes((Join-Path $PSScriptRoot "guest/$name"))
        if ($bytes.Length -gt 131072) { throw 'Guest bundle file exceeds limit.' }
        $bundle += @{ name = $name; data = [Convert]::ToBase64String($bytes); hash = Get-BytesHash $bytes }
    }
    try {
        $staging = Invoke-GuestExchange $Session {
            param($bundle, $sid)
            $ErrorActionPreference = 'Stop'
            $root = 'C:\SkillholdAcceptance'
            $stage = 'directory-preflight'
            $code = 'operation-failed'
            try {
                # Preflight the entire existing bundle before writes or ACL changes.
                $existingRoot = Test-Path -LiteralPath $root
                foreach ($path in @($root, "$root\guest", "$root\queue", "$root\results")) {
                    if (Test-Path -LiteralPath $path) {
                        $item = Get-Item -LiteralPath $path -Force
                        if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe guest directory.' }
                    }
                }
                $ownerPath = "$root\owner.json"
                if ($existingRoot) {
                    $stage = 'owner-preflight'
                    if (-not (Test-Path -LiteralPath $ownerPath)) { $code = 'owner-missing'; throw 'Missing ownership record.' }
                    $code = 'owner-unsafe'
                    $ownerFile = Get-Item -LiteralPath $ownerPath -Force
                    if ($ownerFile.PSIsContainer -or ($ownerFile.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $ownerFile.Length -gt 4096) { throw 'Unsafe ownership record.' }
                    $code = 'owner-invalid'
                    $owner = [IO.File]::ReadAllText($ownerPath) | ConvertFrom-Json
                    if (@($owner.PSObject.Properties).Count -ne 2 -or $owner.schemaVersion -ne 1 -or $owner.guestUserSid -cne $sid) { throw 'Existing staging owner differs.' }
                }
                $stage = 'bundle-preflight'
                $code = 'bundle-unsafe-or-different'
                foreach ($file in $bundle) {
                    if ($file.name -cnotin @('common.ps1', 'worker.ps1', 'native-smoke.ps1', 'bootstrap.ps1', 'baseline.ps1', 'README.md')) { throw 'Invalid bundle name.' }
                    $path = "$root\guest\$($file.name)"
                    if (Test-Path -LiteralPath $path) {
                        if ((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe guest file.' }
                        if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant() -cne $file.hash) { throw 'Existing guest bundle differs.' }
                    }
                }
                $stage = 'directory-create'
                $code = 'operation-failed'
                foreach ($path in @($root, "$root\guest", "$root\queue", "$root\results")) {
                    if (-not (Test-Path -LiteralPath $path)) {
                        $null = New-Item -ItemType Directory -Path $path
                        $stage = 'directory-acl'
                        $acl = New-Object Security.AccessControl.DirectorySecurity
                        $acl.SetAccessRuleProtection($true, $false)
                        foreach ($identity in @($sid, 'S-1-5-32-544', 'S-1-5-18')) {
                            $rule = New-Object Security.AccessControl.FileSystemAccessRule([Security.Principal.SecurityIdentifier]::new($identity), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow')
                            $acl.AddAccessRule($rule)
                        }
                        Set-Acl -LiteralPath $path -AclObject $acl
                        $stage = 'directory-create'
                    }
                }
                $stage = 'owner-write'
                if (-not $existingRoot) { [IO.File]::WriteAllText($ownerPath, (@{ schemaVersion = 1; guestUserSid = $sid } | ConvertTo-Json -Compress)) }
                $stage = 'bundle-write'
                foreach ($file in $bundle) {
                    $path = "$root\guest\$($file.name)"
                    if (-not (Test-Path -LiteralPath $path)) {
                        $temp = $path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
                        try { [IO.File]::WriteAllBytes($temp, [Convert]::FromBase64String($file.data)); [IO.File]::Move($temp, $path) }
                        finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
                    }
                }
                [pscustomobject]@{ staged = $true }
            } catch {
                $type = 'other'
                if ($_.Exception -is [UnauthorizedAccessException]) { $type = 'access-denied' }
                elseif ($_.Exception -is [IO.IOException]) { $type = 'io' }
                elseif ($_.Exception -is [ArgumentException]) { $type = 'argument' }
                elseif ($_.Exception -is [Management.Automation.RuntimeException]) { $type = 'powershell' }
                [pscustomobject]@{ staged = $false; failureStage = $stage; failureCode = $code; failureCategory = 'guest-staging'; failureType = $type }
            }
        } @($bundle, $GuestUserSid) 20
        if ($null -eq $staging -or $staging.staged -isnot [bool]) { throw [InvalidOperationException]::new('Invalid staging response.') }
        if (-not $staging.staged) {
            # Only fixed vocabulary is allowed across the diagnostic boundary.
            if ($staging.failureStage -cnotin @('directory-preflight','owner-preflight','bundle-preflight','directory-create','directory-acl','owner-write','bundle-write') -or
                $staging.failureCode -cnotin @('operation-failed','owner-missing','owner-unsafe','owner-invalid','bundle-unsafe-or-different') -or
                $staging.failureCategory -cne 'guest-staging' -or $staging.failureType -cnotin @('other','access-denied','io','argument','powershell')) { throw [InvalidOperationException]::new('Invalid staging diagnostic.') }
            return [pscustomobject]@{ status = 'UNVERIFIED'; reason = 'Guest staging failed. Existing state is preserved.'; failureStage = $staging.failureStage; failureCode = $staging.failureCode; failureCategory = $staging.failureCategory; failureType = $staging.failureType }
        }
        [pscustomobject]@{ status = 'NEEDS_HUMAN'; reason = 'Run guest/bootstrap.ps1 manually inside the signed-in dedicated guest desktop.' }
    } catch {
        $type = 'other'
        $code = 'transport-exception'
        if ($_.Exception -is [TimeoutException]) { $type = 'timeout'; $code = 'transport-timeout' }
        elseif ($_.Exception -is [Management.Automation.Remoting.PSRemotingTransportException]) { $type = 'remoting' }
        elseif ($_.Exception -is [InvalidOperationException]) { $type = 'invalid-operation' }
        elseif ($_.Exception -is [Management.Automation.RuntimeException]) { $type = 'powershell' }
        [pscustomobject]@{ status = 'UNVERIFIED'; reason = 'Guest staging transport failed or returned an invalid response. Existing state is preserved.'; failureStage = 'transport'; failureCode = $code; failureCategory = 'transport'; failureType = $type }
    }
}

function Assert-GuestResult($Result, [string]$RunId) {
    $fields = @('schemaVersion','runId','scenario','status','reason','startedUtc','completedUtc','checks','evidence')
    if ($null -eq $Result -or @($Result.PSObject.Properties).Count -ne $fields.Count -or
        @($Result.PSObject.Properties.Name | Where-Object { $_ -cnotin $fields }).Count -ne 0) { throw 'Invalid result fields.' }
    if (($Result.schemaVersion -isnot [int] -and $Result.schemaVersion -isnot [long]) -or $Result.schemaVersion -ne 1 -or
        $Result.runId -cne $RunId -or $Result.scenario -cne 'native-smoke' -or
        $Result.status -cnotin @('PASS','FAIL','UNVERIFIED','NEEDS_HUMAN') -or
        $Result.reason -isnot [string] -or $Result.reason.Length -gt 500 -or
        $Result.checks -isnot [array] -or $Result.evidence -isnot [array]) { throw 'Invalid result values.' }
    foreach ($stamp in @($Result.startedUtc, $Result.completedUtc)) {
        $parsed = [DateTimeOffset]::MinValue
        if ($stamp -isnot [string] -or -not [DateTimeOffset]::TryParse($stamp, [ref]$parsed)) { throw 'Invalid result timestamp.' }
    }
    if ($Result.checks.Count -gt 3 -or $Result.evidence.Count -gt 1 -or
        @($Result.evidence | Where-Object { $_ -cne 'synthetic-window.png' }).Count) { throw 'Invalid result evidence.' }
    $expected = @('unlocked-interactive-desktop','native-window-pid-handle','uia-synthetic-label-text')
    foreach ($check in $Result.checks) {
        if (@($check.PSObject.Properties).Count -ne 3 -or
            @($check.PSObject.Properties.Name | Where-Object { $_ -cnotin @('name', 'passed', 'observed') }).Count -or
            $check.name -cnotin $expected -or $check.passed -isnot [bool]) { throw 'Invalid result check.' }
    }
    if ($Result.status -ceq 'PASS' -and ($Result.checks.Count -ne 3 -or
        @($Result.checks | Where-Object { $_.passed -ne $true }).Count -or
        @($Result.checks.name | Select-Object -Unique).Count -ne 3 -or $Result.evidence.Count -ne 0)) { throw 'PASS lacks exact passed checks.' }
    if ($Result.status -ceq 'PASS') {
        $desktop = @($Result.checks | Where-Object name -eq 'unlocked-interactive-desktop')[0].observed
        $window = @($Result.checks | Where-Object name -eq 'native-window-pid-handle')[0].observed
        $label = @($Result.checks | Where-Object name -eq 'uia-synthetic-label-text')[0].observed
        foreach ($number in @($desktop.sessionId, $window.processId, $window.nativeWindowHandle)) {
            if (($number -isnot [int] -and $number -isnot [long]) -or $number -eq 0) { throw 'Missing observed desktop/window identity.' }
        }
        if ($desktop.sessionId -lt 1 -or $desktop.childApartmentState -cne 'MTA' -or $window.processId -lt 1 -or
            $label.name -cne ('Skillhold synthetic ' + $RunId) -or $label.controlType -cnotin @('ControlType.Text', 'ControlType.Pane') -or
            $label.controlClass -cne 'Static' -or $label.ownerVerified -isnot [bool] -or -not $label.ownerVerified -or
            ($label.nativeControlHandle -isnot [int] -and $label.nativeControlHandle -isnot [long]) -or
            $label.nativeControlHandle -eq 0 -or $label.nativeControlHandle -eq $window.nativeWindowHandle) { throw 'Missing observed synthetic control value or owned native Static identity.' }
    }
}

function Invoke-SkillholdScenario {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$Session, [string]$EvidenceRoot = $script:EvidenceDefault,
        [ValidateRange(2,60)][int]$PollSeconds = 30)
    $vm = Get-DirectVM $Session
    $runId = [guid]::NewGuid().ToString('D')
    $directory = Join-Path $EvidenceRoot $runId
    $null = New-Item -ItemType Directory -Path $directory
    $request = [ordered]@{ schemaVersion = 1; runId = $runId; scenario = 'native-smoke'; timeoutSeconds = 20 }
    $requestJson = $request | ConvertTo-Json -Compress
    $checkpoint = @{ schemaVersion = 1; vmGuid = $vm; requestJson = $requestJson; requestHash = Get-BytesHash ([Text.Encoding]::UTF8.GetBytes($requestJson)) }
    Save-Immutable (Join-Path $directory 'request.json') ([Text.Encoding]::UTF8.GetBytes(($checkpoint | ConvertTo-Json -Compress)))
    try {
        $null = Invoke-GuestExchange $Session {
            param($id, $json)
            $ErrorActionPreference = 'Stop'
            foreach ($path in @('C:\SkillholdAcceptance', 'C:\SkillholdAcceptance\queue')) {
                $item = Get-Item -LiteralPath $path -Force
                if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe queue.' }
            }
            $path = "C:\SkillholdAcceptance\queue\$id.json"
            $temp = $path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
            try { [IO.File]::WriteAllText($temp, $json, [Text.UTF8Encoding]::new($false)); [IO.File]::Move($temp, $path) }
            finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp -Force } }
        } @($runId, $requestJson) 10
    } catch { return New-HostObservation $directory $runId 'UNVERIFIED' 'Dispatch unconfirmed; resume this runId without resubmitting.' }
    Resume-SkillholdScenario -Session $Session -RunId $runId -EvidenceRoot $EvidenceRoot -PollSeconds $PollSeconds
}

function New-HostObservation($Directory, $RunId, $Status, $Reason) {
    $observation = [pscustomobject]@{ runId = $RunId; status = $Status; reason = $Reason; evidenceDirectory = $Directory }
    Save-Immutable (Join-Path $Directory ('transport-' + [guid]::NewGuid().ToString('N') + '.json')) ([Text.Encoding]::UTF8.GetBytes(($observation | ConvertTo-Json -Compress)))
    return $observation
}

function Resume-SkillholdScenario {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$Session, [Parameter(Mandatory = $true)][guid]$RunId,
        [string]$EvidenceRoot = $script:EvidenceDefault, [ValidateRange(2,60)][int]$PollSeconds = 30)
    $vm = Get-DirectVM $Session
    $id = $RunId.ToString('D')
    $directory = Join-Path $EvidenceRoot $id
    $path = Join-Path $directory 'request.json'
    if ((Get-Item -LiteralPath $path).Length -gt 4096) { throw 'Invalid checkpoint size.' }
    $checkpoint = [IO.File]::ReadAllText($path) | ConvertFrom-Json
    if (@($checkpoint.PSObject.Properties).Count -ne 4 -or $checkpoint.schemaVersion -isnot [int] -or $checkpoint.schemaVersion -ne 1 -or $checkpoint.vmGuid -cne $vm -or
        $checkpoint.requestJson -isnot [string] -or $checkpoint.requestHash -isnot [string] -or
        $checkpoint.requestHash -cne (Get-BytesHash ([Text.Encoding]::UTF8.GetBytes($checkpoint.requestJson)))) { throw 'Checkpoint VM/request binding differs.' }
    $request = $checkpoint.requestJson | ConvertFrom-Json
    if (@($request.PSObject.Properties).Count -ne 4 -or $request.schemaVersion -isnot [int] -or $request.schemaVersion -ne 1 -or $request.runId -cne $id -or
        $request.timeoutSeconds -isnot [int] -or
        $request.scenario -cne 'native-smoke' -or $request.timeoutSeconds -ne 20) { throw 'Checkpoint request differs.' }
    $clock = [Diagnostics.Stopwatch]::StartNew()
    try {
        do {
            $remaining = [int][Math]::Floor($PollSeconds - $clock.Elapsed.TotalSeconds)
            if ($remaining -lt 1) { break }
            $packet = Invoke-GuestExchange $Session {
                param($id)
                $ErrorActionPreference = 'Stop'
                $root = 'C:\SkillholdAcceptance'
                $dir = "$root\results\$id"
                foreach ($p in @($root, "$root\results", $dir)) {
                    if (-not (Test-Path -LiteralPath $p)) { return }
                    $item = Get-Item -LiteralPath $p -Force
                    if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe result directory.' }
                }
                $path = "$dir\result.json"
                if (-not (Test-Path -LiteralPath $path)) { return }
                function Read-Bounded($path, $limit) {
                    $item = Get-Item -LiteralPath $path -Force
                    if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $item.Length -gt $limit) { throw 'Unsafe evidence file.' }
                    return [Convert]::ToBase64String([IO.File]::ReadAllBytes($path))
                }
                $data = Read-Bounded $path 32768
                $result = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($data)) | ConvertFrom-Json
                $png = $null
                if (@($result.evidence).Count -eq 1 -and $result.evidence[0] -ceq 'synthetic-window.png') { $png = Read-Bounded "$dir\synthetic-window.png" 2097152 }
                @{ result = $data; png = $png }
            } @($id) ([Math]::Min(10, $remaining))
            if ($null -ne $packet) {
                $bytes = [Convert]::FromBase64String($packet.result)
                if ($bytes.Length -gt 32768) { throw 'Result too large.' }
                $result = [Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
                Assert-GuestResult $result $id
                $existingFinal = Join-Path $directory 'result.json'
                if ((Test-Path -LiteralPath $existingFinal) -and (Get-BytesHash ([IO.File]::ReadAllBytes($existingFinal))) -cne (Get-BytesHash $bytes)) { throw 'Existing immutable final differs.' }
                $hashes = [ordered]@{ 'result.json' = Get-BytesHash $bytes }
                if ($result.evidence.Count -eq 1) {
                    $png = [Convert]::FromBase64String($packet.png)
                    if ($png.Length -gt 2097152 -or $png.Length -lt 8 -or [BitConverter]::ToString($png[0..7]) -cne '89-50-4E-47-0D-0A-1A-0A') { throw 'Invalid PNG evidence.' }
                    Save-Immutable (Join-Path $directory 'synthetic-window.png') $png
                    $hashes['synthetic-window.png'] = Get-BytesHash $png
                }
                Save-Immutable (Join-Path $directory 'result.json') $bytes
                Save-Immutable (Join-Path $directory 'hashes.json') ([Text.Encoding]::UTF8.GetBytes(($hashes | ConvertTo-Json -Compress)))
                return New-HostObservation $directory $id $result.status $result.reason
            }
            $delay = [Math]::Min(250, [Math]::Max(0, ($PollSeconds * 1000 - $clock.ElapsedMilliseconds)))
            if ($delay -gt 0) { Start-Sleep -Milliseconds $delay }
        } while ($clock.Elapsed.TotalSeconds -lt $PollSeconds)
        return New-HostObservation $directory $id 'UNVERIFIED' 'Host collection deadline exceeded; resume the same runId.'
    } catch { return New-HostObservation $directory $id 'UNVERIFIED' 'Guest transport or result validation failed; preserved checkpoint can be resumed.' }
}

function Get-SkillholdBaseline {
    [CmdletBinding()]
    param([Parameter(Mandatory = $true)]$Session,
        [ValidateSet('clean-windows', 'automation-ready-product-absent')][string]$Phase = 'clean-windows',
        [string]$EvidenceRoot = $script:BaselineEvidenceDefault)
    $vm = Get-DirectVM $Session
    try {
        $json = Invoke-GuestExchange $Session {
            param($phase)
            $command = @'
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
try { & 'C:\SkillholdAcceptance\guest\baseline.ps1' -DedicatedGuest -Phase '__PHASE__' }
catch {
    [ordered]@{ schemaVersion = 1; phase = '__PHASE__'; status = 'UNVERIFIED'; baselineReady = $false;
        reason = 'Guest inventory raised an exception. No checkpoint is established.';
        failureCategory = $_.CategoryInfo.Category.ToString(); failureLine = [int]$_.InvocationInfo.ScriptLineNumber } | ConvertTo-Json -Compress
}
'@
            if ($phase -cnotin @('clean-windows', 'automation-ready-product-absent')) { throw 'Invalid baseline phase.' }
            $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command.Replace('__PHASE__', $phase)))
            & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -EncodedCommand $encoded
            if ($LASTEXITCODE -ne 0) { throw 'Guest baseline inventory failed.' }
        } @($Phase) 20
        if ($json -isnot [string] -or [Text.Encoding]::UTF8.GetByteCount($json) -gt 32768) { throw 'Invalid baseline output.' }
        $baseline = $json | ConvertFrom-Json
        if ($baseline.schemaVersion -ne 1 -or $baseline.phase -cne $Phase -or $baseline.baselineReady -isnot [bool] -or
            $baseline.status -cnotin @('PASS', 'UNVERIFIED') -or ($baseline.status -ceq 'PASS' -and -not $baseline.baselineReady)) { throw 'Invalid baseline inventory.' }
        $directory = Join-Path $EvidenceRoot ('baselines/' + $vm)
        $null = New-Item -ItemType Directory -Path $directory -Force
        $path = Join-Path $directory ($Phase + '-' + [guid]::NewGuid().ToString('D') + '.json')
        $record = @{ schemaVersion = 1; vmGuid = $vm; baseline = $baseline }
        Save-Immutable $path ([Text.Encoding]::UTF8.GetBytes(($record | ConvertTo-Json -Depth 8)))
        [pscustomobject]@{ status = $baseline.status; phase = $Phase; baselineReady = $baseline.baselineReady; evidencePath = $path }
    } catch { [pscustomobject]@{ status = 'UNVERIFIED'; reason = 'Guest baseline could not be collected. No checkpoint should be named from this attempt.'; failureCategory = $_.CategoryInfo.Category.ToString(); failureLine = [int]$_.InvocationInfo.ScriptLineNumber } }
}

Export-ModuleMember -Function Initialize-SkillholdGuest, Invoke-SkillholdScenario, Resume-SkillholdScenario, Get-SkillholdBaseline
