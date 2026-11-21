# Run in the host process that already owns the authenticated PowerShell Direct session.
[CmdletBinding()]
param([Parameter(Mandatory = $true)][guid]$RunId)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$configure = {
    param($Hashes)
    Set-StrictMode -Version Latest
    $ErrorActionPreference = 'Stop'
    function Invoke-WorkerConfiguration {
        param($Hashes, [string]$Sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value)
        $root = 'C:\SkillholdAcceptance'
        foreach ($path in @('C:\', $root, "$root\guest", "$root\queue", "$root\results")) {
            $item = Get-Item -LiteralPath $path -Force
            if (-not $item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe bundle directory.' }
        }
        foreach ($file in $Hashes) {
            if ($file.name -cnotin @('common.ps1','worker.ps1','native-smoke.ps1','bootstrap.ps1','baseline.ps1','README.md')) { throw 'Invalid bundle name.' }
            $path = "$root\guest\$($file.name)"
            $item = Get-Item -LiteralPath $path -Force
            if ($item.PSIsContainer -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $file.hash) { throw 'Reviewed bundle differs.' }
        }
        $ownerPath = "$root\owner.json"
        $ownerItem = Get-Item -LiteralPath $ownerPath -Force
        if ($ownerItem.PSIsContainer -or ($ownerItem.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $ownerItem.Length -gt 4096) { throw 'Unsafe owner record.' }
        $owner = Get-Content -LiteralPath $ownerPath -Raw | ConvertFrom-Json
        if ($owner.schemaVersion -ne 1 -or $owner.guestUserSid -cne $Sid) { throw 'Bundle owner differs.' }
        $desktopIds = @(foreach ($process in @(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'")) {
            if ($process.SessionId -gt 0) {
                $identity = Invoke-CimMethod -InputObject $process -MethodName GetOwnerSid
                if ($identity.ReturnValue -ne 0) { return [pscustomobject]@{ status = 'NEEDS_HUMAN'; code = 'desktop-owner-unavailable'; registered = $false; started = $false } }
                if ($identity.Sid -ceq $Sid) { [int]$process.SessionId }
            }
        })
        $desktopIds = @($desktopIds | Select-Object -Unique)
        if ($desktopIds.Count -ne 1) { return [pscustomobject]@{ status = 'NEEDS_HUMAN'; code = 'desktop-owner-unavailable'; registered = $false; started = $false } }
        $worker = "$root\guest\worker.ps1"
        $action = New-ScheduledTaskAction -Execute "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -Argument ('-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File "' + $worker + '"')
        $name = 'SkillholdAcceptance-' + $Sid
        $existing = @(Get-ScheduledTask -TaskName $name -TaskPath '\' -ErrorAction SilentlyContinue)
        $registered = $false
        if ($existing.Count -gt 0) {
            if ($existing.Count -ne 1) { return [pscustomobject]@{ status = 'NEEDS_HUMAN'; code = 'existing-task-differs'; registered = $false; started = $false } }
            $principalId = [string]$existing[0].Principal.UserId
            $principalSid = $(if ($principalId -match '^S-1-') { [Security.Principal.SecurityIdentifier]::new($principalId).Value }
                else { [Security.Principal.NTAccount]::new($principalId).Translate([Security.Principal.SecurityIdentifier]).Value })
            if ($existing.Count -ne 1 -or @($existing[0].Actions).Count -ne 1 -or
                $existing[0].Actions[0].Execute -ine $action.Execute -or $existing[0].Actions[0].Arguments -cne $action.Arguments -or
                $principalSid -cne $Sid -or $existing[0].Principal.LogonType.ToString() -cne 'Interactive' -or
                $existing[0].Principal.RunLevel.ToString() -cne 'Limited') {
                return [pscustomobject]@{ status = 'NEEDS_HUMAN'; code = 'existing-task-differs'; registered = $false; started = $false }
            }
        } else {
            $trigger = New-ScheduledTaskTrigger -AtLogOn -User $Sid
            $principal = New-ScheduledTaskPrincipal -UserId $Sid -LogonType Interactive -RunLevel Limited
            $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew -RestartCount 3 -RestartInterval (New-TimeSpan -Minutes 1) -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries
            $null = Register-ScheduledTask -TaskName $name -TaskPath '\' -Action $action -Trigger $trigger -Principal $principal -Settings $settings
            $registered = $true
        }
        $started = $false
        if ($registered -or $existing[0].State.ToString() -cne 'Running') {
            Start-ScheduledTask -TaskName $name -TaskPath '\'
            $started = $true
        }
        [pscustomobject]@{ status = 'PASS'; code = 'expected-task-ready'; registered = $registered; started = $started }
    }
    Invoke-WorkerConfiguration -Hashes $Hashes
}
$record = [ordered]@{ schemaVersion = 1; runId = $RunId.ToString('D'); status = 'UNVERIFIED'; configuration = $null; smoke = $null; baseline = $null }
$step = 'session-selection'
try {
    $session = @(Get-PSSession | Where-Object {
        $_.Runspace.ConnectionInfo.GetType().FullName -ceq 'System.Management.Automation.Runspaces.VMConnectionInfo' -and
        $_.Runspace.ConnectionInfo.VMGuid -eq [guid]'3d705911-139f-44e1-909c-94f9786ec130' -and
        $_.State.ToString() -ceq 'Opened' -and $_.Availability.ToString() -ceq 'Available'
    } | Sort-Object Id -Descending | Select-Object -First 1)
    if ($session.Count -eq 0) { $record.status = 'NEEDS_HUMAN'; $record['failureCode'] = 'available-session-unavailable' }
    else {
        $module = Import-Module (Join-Path $PSScriptRoot 'host.psm1') -Force -PassThru
        $hashes = @(foreach ($name in @('common.ps1','worker.ps1','native-smoke.ps1','bootstrap.ps1','baseline.ps1','README.md')) {
            @{ name = $name; hash = (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot "guest/$name") -Algorithm SHA256).Hash }
        })
        $step = 'configure-interactive-task'
        $result = @(& $module { param($s,$block,$hashes) Invoke-GuestExchange $s $block @(,$hashes) 20 } $session[0] $configure $hashes)
        if ($result.Count -ne 1) { throw 'Invalid configuration response.' }
        $result = $result[0]
        if ($result.status -cnotin @('PASS','NEEDS_HUMAN') -or $result.code -cnotin @('expected-task-ready','desktop-owner-unavailable','existing-task-differs') -or
            $result.registered -isnot [bool] -or $result.started -isnot [bool] -or
            ($result.status -ceq 'PASS') -ne ($result.code -ceq 'expected-task-ready')) { throw 'Invalid configuration response.' }
        $record.configuration = @{ status = [string]$result.status; code = [string]$result.code; registered = $result.registered; started = $result.started }
        $record.status = $result.status
        if ($result.status -ceq 'PASS') {
            $step = 'resume-original-run'
            $record.smoke = Resume-SkillholdScenario -Session $session[0] -RunId $RunId
            $record.status = $record.smoke.status
            if ($record.smoke.status -ceq 'PASS') {
                $step = 'ready-baseline'
                $record.baseline = Get-SkillholdBaseline -Session $session[0] -Phase automation-ready-product-absent
                $record.status = $record.baseline.status
            }
        }
    }
} catch { $record.status = 'UNVERIFIED'; $record['failureCode'] = 'configuration-or-observation-failed'; $record['failureStage'] = $step; $record['failureCategory'] = $_.CategoryInfo.Category.ToString() }
$reportRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../../.artifacts/windows-acceptance'))
$null = New-Item -ItemType Directory -Path $reportRoot -Force
$path = Join-Path $reportRoot ('start-worker-' + [guid]::NewGuid().ToString('D') + '.json')
$record['reportPath'] = $path
$json = $record | ConvertTo-Json -Depth 8
[IO.File]::WriteAllText($path, $json)
$json
