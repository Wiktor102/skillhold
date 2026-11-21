# Inert fixtures only. Executes the real archive function against private temp roots.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'upgrade-runner.ps1'), [ref]$tokens, [ref]$errors)
Assert ($errors.Count -eq 0) 'Runner parse failed.'
$definition = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq 'Invoke-RunnerUpgrade' }, $true)
Invoke-Expression $definition.Extent.Text
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$id = '11111111-1111-4111-8111-111111111111'
$names = @('common.ps1','worker.ps1','native-smoke.ps1','bootstrap.ps1','baseline.ps1','README.md')
$script:stops = 0; $script:starts = 0; $script:active = $false; $script:running = $false
function Get-CimInstance {
    param($ClassName)
    if ($script:active) { [pscustomobject]@{ CommandLine = 'powershell.exe -File C:\synthetic\native-smoke.ps1' } }
    if ($script:running) { [pscustomobject]@{ CommandLine = ('powershell.exe -File "' + $script:root + '\guest\worker.ps1"') } }
}
function Get-ScheduledTask {
    param($TaskName, $TaskPath)
    Assert ($TaskName -ceq "SkillholdAcceptance-$sid" -and $TaskPath -ceq '\') 'Wrong task queried.'
    $script:task
}
function Stop-ScheduledTask {
    param($TaskName, $TaskPath)
    Assert ($TaskName -ceq "SkillholdAcceptance-$sid" -and $TaskPath -ceq '\') 'Wrong task stopped.'
    $script:stops++
    $script:task.State = 'Ready'
    $script:running = $false
}
function Start-ScheduledTask {
    param($TaskName, $TaskPath)
    Assert ($TaskName -ceq "SkillholdAcceptance-$sid" -and $TaskPath -ceq '\') 'Wrong task started.'
    $script:starts++
}
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-upgrade-' + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory -Path $fixture
# Protect synthetic fixture contents with the same private-root identities.
$acl = New-Object Security.AccessControl.DirectorySecurity
$acl.SetAccessRuleProtection($true, $false)
foreach ($identity in @($sid, 'S-1-5-32-544', 'S-1-5-18')) {
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($identity), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
}
Set-Acl -LiteralPath $fixture -AclObject $acl
try {
    foreach ($case in @('hash','queue','native','task','extra','success','principal-alias')) {
        $script:root = Join-Path $fixture $case
        foreach ($dir in @('guest','queue',"results\$id")) { $null = New-Item -ItemType Directory -Path (Join-Path $root $dir) -Force }
        @{ schemaVersion = 1; guestUserSid = $sid } | ConvertTo-Json | Set-Content "$root\owner.json"
        $oldResult = @{ schemaVersion = 1; runId = $id; scenario = 'native-smoke'; status = 'FAIL' } | ConvertTo-Json
        [IO.File]::WriteAllText("$root\results\$id\result.json", $oldResult)
        $hashes = @(foreach ($name in $names) {
            [IO.File]::WriteAllBytes("$root\guest\$name", [Text.Encoding]::UTF8.GetBytes("synthetic old $name"))
            @{ name = $name; sha256 = (Get-FileHash -LiteralPath "$root\guest\$name" -Algorithm SHA256).Hash }
        })
        $script:task = [pscustomobject]@{
            Actions = @([pscustomobject]@{ Execute = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"; Arguments = '-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File "' + "$root\guest\worker.ps1" + '"' })
            Principal = [pscustomobject]@{ UserId = $sid; LogonType = 'Interactive'; RunLevel = 'Limited' }
            State = 'Running'
        }
        $script:active = $case -ceq 'native'
        $script:running = $true
        $script:stops = 0
        if ($case -ceq 'hash') { [IO.File]::WriteAllText("$root\guest\common.ps1", 'changed') }
        if ($case -ceq 'queue') { [IO.File]::WriteAllText("$root\queue\synthetic.json.claimed", '{}') }
        if ($case -ceq 'task') { $script:task.Principal.RunLevel = 'Highest' }
        if ($case -ceq 'extra') { $null = New-Item -ItemType Directory -Path "$root\guest\extra" }
        if ($case -ceq 'principal-alias') { $script:task.Principal.UserId = [Security.Principal.WindowsIdentity]::GetCurrent().Name }
        $r = Invoke-RunnerUpgrade archive $hashes $id $root $sid
        if ($case -cnotin @('success','principal-alias')) {
            Assert ($r.status -ceq 'UNVERIFIED' -and $script:stops -eq 0 -and (Test-Path "$root\guest") -and -not (Test-Path "$root\bundles")) "Mutation on rejected $case."
            continue
        }
        Assert ($r.status -ceq 'PASS' -and $script:stops -eq 1 -and -not (Test-Path "$root\guest")) 'Archive failed.'
        $archive = Join-Path $root $r.archive
        foreach ($file in $hashes) { Assert ((Get-FileHash -LiteralPath (Join-Path $archive $file.name)).Hash -ceq $file.sha256) 'Archived bytes changed.' }
        Assert ([IO.File]::ReadAllText("$root\results\$id\result.json") -ceq $oldResult) 'Failed evidence changed.'
        # Mock staging by publishing new synthetic files, then exercise the actual restart hash guard.
        $null = New-Item -ItemType Directory -Path "$root\guest"
        $new = @(foreach ($name in $names) {
            [IO.File]::WriteAllText("$root\guest\$name", "synthetic new $name")
            @{ name = $name; sha256 = (Get-FileHash -LiteralPath "$root\guest\$name").Hash }
        })
        $script:starts = 0
        $r = Invoke-RunnerUpgrade start $hashes $id $root $sid
        Assert ($r.status -ceq 'UNVERIFIED' -and $script:starts -eq 0) 'Old hashes allowed restart.'
        $r = Invoke-RunnerUpgrade start $new $id $root $sid
        Assert ($r.status -ceq 'PASS' -and $script:starts -eq 1) 'Reviewed new hashes did not restart.'
        Assert (Test-Path -LiteralPath $archive) 'Archive removed.'
    }
} finally {
    $resolved = [IO.Path]::GetFullPath($fixture)
    Assert ($resolved.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase)) 'Unsafe fixture cleanup.'
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
$commands = @($ast.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() })
foreach ($forbidden in @('New-PSSession','Remove-PSSession','Register-ScheduledTask','Stop-Process','Stop-VM','Checkpoint-VM','Resume-SkillholdScenario')) { Assert ($forbidden -notin $commands) "Forbidden command $forbidden." }
Assert ($ast.Extent.Text -match "Invoke-GuestExchange .* 25") 'Bounded exchange missing.'
'PASS: real archive bytes, no mutation on rejected inputs, preserved failed evidence and new-bundle restart hashes; no VM/task/UI invoked.'
$wrapperRoot = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-upgrade-wrapper-' + [guid]::NewGuid().ToString('N'))
$directory = Join-Path $wrapperRoot 'install/windows/acceptance'
$null = New-Item -ItemType Directory -Path "$directory/guest" -Force
Copy-Item (Join-Path $PSScriptRoot 'upgrade-runner.ps1') "$directory/upgrade-runner.ps1"
$evidence = Join-Path $wrapperRoot ".artifacts/windows-acceptance/runs/$id"
$null = New-Item -ItemType Directory -Path $evidence -Force
$files = @(foreach ($name in $names) {
    [IO.File]::WriteAllText("$directory/guest/$name", 'synthetic reviewed new')
    @{ name = $name; sha256 = ('A' * 64) }
})
$manifestPath = Join-Path $wrapperRoot 'before.json'
@{ schemaVersion = 1; verifiedGuestByRun = $id; files = $files } | ConvertTo-Json -Depth 5 | Set-Content $manifestPath
@{ schemaVersion = 1; vmGuid = '3d705911-139f-44e1-909c-94f9786ec130'; requestJson = (@{ runId = $id; scenario = 'native-smoke' } | ConvertTo-Json -Compress) } | ConvertTo-Json | Set-Content "$evidence/request.json"
@{ schemaVersion = 1; runId = $id; scenario = 'native-smoke'; status = 'FAIL' } | ConvertTo-Json | Set-Content "$evidence/result.json"
$moduleText = @'
Set-StrictMode -Version Latest
function Invoke-GuestExchange($s,$b,$arguments,$seconds) {
    if ($s.Id -ne 9 -or $seconds -ne 25 -or @($arguments[1]).Count -ne 6) { throw 'Wrong exchange selection.' }
    $global:upgradeCalls.Add($arguments[0])
    [pscustomobject]@{ status = 'PASS'; archive = 'bundles\archive-11111111-1111-4111-8111-111111111111'; sid = 'S-1-5-21-111-222-333-1001' }
}
function Initialize-SkillholdGuest($Session,$GuestUserSid) {
    $global:upgradeCalls.Add('stage')
    if ($global:upgradeStageFails) { return [pscustomobject]@{ status = 'UNVERIFIED' } }
    [pscustomobject]@{ status = 'NEEDS_HUMAN' }
}
function Invoke-SkillholdScenario($Session) {
    $global:upgradeCalls.Add('smoke')
    [pscustomobject]@{ status = 'PASS'; runId = '22222222-2222-4222-8222-222222222222' }
}
function Get-SkillholdBaseline($Session,$Phase) {
    if ($Phase -cne 'automation-ready-product-absent') { throw 'Wrong baseline.' }
    $global:upgradeCalls.Add('baseline')
    [pscustomobject]@{ status = 'PASS' }
}
Export-ModuleMember -Function Initialize-SkillholdGuest,Invoke-SkillholdScenario,Get-SkillholdBaseline
'@
[IO.File]::WriteAllText("$directory/host.psm1", $moduleText)
function Get-PSSession {
    foreach ($number in @(1,9,12,15)) {
        $connection = [pscustomobject]@{ VMGuid = $(if ($number -eq 15) { [guid]::Empty } else { [guid]'3d705911-139f-44e1-909c-94f9786ec130' }) }
        $connection | Add-Member ScriptMethod GetType { [pscustomobject]@{ FullName = 'System.Management.Automation.Runspaces.VMConnectionInfo' } } -Force
        [pscustomobject]@{ Id = $number; State = 'Opened'; Availability = $(if ($number -eq 12) { 'Busy' } else { 'Available' }); Runspace = [pscustomobject]@{ ConnectionInfo = $connection } }
    }
}
try {
    $global:upgradeCalls = [Collections.Generic.List[string]]::new()
    $global:upgradeStageFails = $false
    $r = (& "$directory/upgrade-runner.ps1" -PreviousRunId $id -BeforeManifestPath $manifestPath) | ConvertFrom-Json
    Assert ($r.status -ceq 'PASS' -and ($global:upgradeCalls -join ',') -ceq 'archive,stage,start,smoke,baseline') 'Host orchestration failed.'
    Assert ($r.smoke.runId -cne $id -and (Test-Path -LiteralPath $r.reportPath)) 'New run/report missing.'
    $global:upgradeCalls.Clear()
    $global:upgradeStageFails = $true
    $r = (& "$directory/upgrade-runner.ps1" -PreviousRunId $id -BeforeManifestPath $manifestPath) | ConvertFrom-Json
    Assert ($r.status -ceq 'UNVERIFIED' -and $r.archive -match '^bundles\\archive-' -and ($global:upgradeCalls -join ',') -ceq 'archive,stage') 'Partial failure continued or lost archive.'
    $global:upgradeCalls.Clear()
    $files[0].sha256 = 'invalid'
    @{ schemaVersion = 1; verifiedGuestByRun = $id; files = $files } | ConvertTo-Json -Depth 5 | Set-Content $manifestPath
    $r = (& "$directory/upgrade-runner.ps1" -PreviousRunId $id -BeforeManifestPath $manifestPath) | ConvertFrom-Json
    Assert ($r.status -ceq 'UNVERIFIED' -and $global:upgradeCalls.Count -eq 0) 'Invalid manifest reached guest.'
} finally {
    Get-Module | Where-Object { $_.Path -eq "$directory/host.psm1" } | Remove-Module
    $resolved = [IO.Path]::GetFullPath($wrapperRoot)
    Assert ($resolved.StartsWith([IO.Path]::GetTempPath(), [StringComparison]::OrdinalIgnoreCase)) 'Unsafe wrapper cleanup.'
    Remove-Item -LiteralPath $resolved -Recurse -Force
    Remove-Variable upgradeCalls,upgradeStageFails -Scope Global
}
'PASS: host session selection, manifest preflight, ordered staging/restart/new smoke/baseline and partial-failure stop.'
