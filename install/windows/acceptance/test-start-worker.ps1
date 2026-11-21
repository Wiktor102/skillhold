# Inert tests execute the actual configuration function. No VM, tasks or UI.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
$source = Join-Path $PSScriptRoot 'start-worker.ps1'
$tokens = $null; $errors = $null
$ast = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$errors)
Assert ($errors.Count -eq 0) 'Parse failed.'
$definition = $ast.Find({ param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq 'Invoke-WorkerConfiguration' }, $true)
Invoke-Expression $definition.Extent.Text
$sid = 'S-1-5-21-111-222-333-1001'
$script:registrations = 0; $script:starts = 0; $script:desktop = $true; $script:existing = $null
$script:unsafe = $false; $script:badHash = $false
function Get-Item {
    param($LiteralPath, [switch]$Force)
    [pscustomobject]@{ PSIsContainer = $LiteralPath -notmatch '\.(ps1|md|json)$'; Attributes = $(if ($script:unsafe) { [IO.FileAttributes]::ReparsePoint } else { [IO.FileAttributes]::Normal }); Length = 100 }
}
function Get-FileHash { param($LiteralPath, $Algorithm) [pscustomobject]@{ Hash = $(if ($script:badHash) { 'different' } else { 'reviewed' }) } }
function Get-Content { param($LiteralPath, [switch]$Raw) @{ schemaVersion = 1; guestUserSid = $sid } | ConvertTo-Json }
function Get-CimInstance { param($ClassName, $Filter) if ($script:desktop) { [pscustomobject]@{ SessionId = 2 } } }
function Invoke-CimMethod { param($InputObject, $MethodName) [pscustomobject]@{ ReturnValue = 0; Sid = $sid } }
function New-ScheduledTaskAction { param($Execute, $Argument) [pscustomobject]@{ Execute = $Execute; Arguments = $Argument } }
function Get-ScheduledTask { param($TaskName, $TaskPath, $ErrorAction) Assert ($TaskName -ceq "SkillholdAcceptance-$sid" -and $TaskPath -ceq '\') 'Unexpected task queried.'; if ($null -ne $script:existing) { $script:existing } }
function New-ScheduledTaskTrigger { param([switch]$AtLogOn, $User) Assert ($AtLogOn -and $User -ceq $sid) 'Wrong trigger.'; 'trigger' }
function New-ScheduledTaskPrincipal { param($UserId, $LogonType, $RunLevel) Assert ($UserId -ceq $sid -and $LogonType -ceq 'Interactive' -and $RunLevel -ceq 'Limited') 'Wrong principal.'; 'principal' }
function New-ScheduledTaskSettingsSet { param($ExecutionTimeLimit, $MultipleInstances, $RestartCount, $RestartInterval, [switch]$AllowStartIfOnBatteries, [switch]$DontStopIfGoingOnBatteries) 'settings' }
function Register-ScheduledTask { param($TaskName, $TaskPath, $Action, $Trigger, $Principal, $Settings) $script:registrations++ }
function Start-ScheduledTask { param($TaskName, $TaskPath) Assert ($TaskName -ceq "SkillholdAcceptance-$sid" -and $TaskPath -ceq '\') 'Arbitrary task started.'; $script:starts++ }
$hashes = @(@{ name = 'worker.ps1'; hash = 'reviewed' })
$script:desktop = $false
$r = Invoke-WorkerConfiguration $hashes $sid
Assert ($r.status -ceq 'NEEDS_HUMAN' -and $script:registrations -eq 0 -and $script:starts -eq 0) 'Desktop absence mutated tasks.'
$script:desktop = $true
$r = Invoke-WorkerConfiguration $hashes $sid
Assert ($r.registered -and $r.started -and $script:registrations -eq 1 -and $script:starts -eq 1) 'Registration missing.'
$script:existing = [pscustomobject]@{
    Actions = @([pscustomobject]@{ Execute = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"; Arguments = '-NoProfile -NonInteractive -ExecutionPolicy RemoteSigned -WindowStyle Hidden -File "C:\SkillholdAcceptance\guest\worker.ps1"' })
    Principal = [pscustomobject]@{ UserId = $sid; LogonType = 'Interactive'; RunLevel = 'Highest' }; State = 'Ready'
}
$r = Invoke-WorkerConfiguration $hashes $sid
Assert ($r.code -ceq 'existing-task-differs' -and $script:registrations -eq 1 -and $script:starts -eq 1) 'Highest task modified.'
$script:existing.Principal.RunLevel = 'Limited'
$r = Invoke-WorkerConfiguration $hashes $sid
Assert (-not $r.registered -and $r.started -and $script:registrations -eq 1 -and $script:starts -eq 2) 'Matching task not reused.'
$script:existing.State = 'Running'
$r = Invoke-WorkerConfiguration $hashes $sid
Assert (-not $r.registered -and -not $r.started -and $script:starts -eq 2) 'Running task restarted.'
$fixtureSid = $sid
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
$script:existing.Principal.UserId = [Security.Principal.WindowsIdentity]::GetCurrent().Name
$r = Invoke-WorkerConfiguration $hashes $sid
Assert ($r.code -ceq 'expected-task-ready' -and -not $r.started) 'Equivalent principal alias was rejected.'
$sid = $fixtureSid
$script:existing.Principal.UserId = $sid
foreach ($case in @('unsafe','badHash')) {
    Set-Variable -Name $case -Scope Script -Value $true
    $failed = $false
    try { $null = Invoke-WorkerConfiguration $hashes $sid } catch { $failed = $true }
    Set-Variable -Name $case -Scope Script -Value $false
    Assert $failed 'Unsafe bundle accepted.'
}
# AST checks forbid new sessions, requests, task replacement and VM lifecycle changes.
$commands = @($ast.FindAll({ param($n) $n -is [Management.Automation.Language.CommandAst] }, $true))
$names = @($commands | ForEach-Object { $_.GetCommandName() })
foreach ($forbidden in @('New-PSSession','Remove-PSSession','Invoke-SkillholdScenario','Stop-VM','Checkpoint-VM')) { Assert ($forbidden -notin $names) "Forbidden command: $forbidden" }
$register = @($commands | Where-Object { $_.GetCommandName() -ceq 'Register-ScheduledTask' })
Assert ($register.Count -eq 1 -and $register[0].Extent.Text -notmatch '-Force') 'Task overwrite allowed.'
$resume = @($commands | Where-Object { $_.GetCommandName() -ceq 'Resume-SkillholdScenario' })
Assert ($resume.Count -eq 1 -and $resume[0].Extent.Text -match '-RunId \$RunId') 'Original run not resumed.'
Assert ($ast.Extent.Text -match 'Invoke-GuestExchange \$s \$block @\(,\$hashes\) 20') 'Configuration deadline changed.'
Remove-Item Function:Get-Item, Function:Get-FileHash, Function:Get-Content
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-worker-' + [guid]::NewGuid().ToString('N'))
$dir = Join-Path $fixture 'install/windows/acceptance'
$null = New-Item -ItemType Directory -Path (Join-Path $dir 'guest') -Force
Copy-Item $source (Join-Path $dir 'start-worker.ps1')
foreach ($name in @('common.ps1','worker.ps1','native-smoke.ps1','bootstrap.ps1','baseline.ps1','README.md')) { [IO.File]::WriteAllText((Join-Path $dir "guest/$name"), 'inert') }
$moduleText = @'
Set-StrictMode -Version Latest
function Invoke-GuestExchange($s,$block,$arguments,$seconds) {
    if ($s.Id -ne 9 -or $seconds -ne 20 -or @($arguments[0]).Count -ne 6) { throw 'Wrong session, bundle or deadline.' }
    if ($global:workerMalformed) { return [pscustomobject]@{} }
    [pscustomobject]@{ status = 'PASS'; code = 'expected-task-ready'; registered = $false; started = $false }
}
function Resume-SkillholdScenario($Session,$RunId) {
    if ($RunId -ne [guid]'11111111-1111-4111-8111-111111111111') { throw 'Run changed.' }
    $global:workerResumes++
    [pscustomobject]@{ status = 'PASS' }
}
function Get-SkillholdBaseline($Session,$Phase) {
    if ($Phase -cne 'automation-ready-product-absent') { throw 'Wrong phase.' }
    $global:workerBaselines++
    [pscustomobject]@{ status = 'PASS'; baselineReady = $true }
}
Export-ModuleMember -Function Resume-SkillholdScenario,Get-SkillholdBaseline
'@
[IO.File]::WriteAllText((Join-Path $dir 'host.psm1'), $moduleText)
function New-PSSession { throw 'New sessions forbidden.' }
function Remove-PSSession { throw 'Caller session must survive.' }
function Invoke-SkillholdScenario { throw 'Resubmission forbidden.' }
function Get-PSSession {
    foreach ($id in @(1,9,3,12,15)) {
        $connection = [pscustomobject]@{ VMGuid = $(if ($id -eq 15) { [guid]::Empty } else { [guid]'3d705911-139f-44e1-909c-94f9786ec130' }) }
        $connection | Add-Member ScriptMethod GetType { [pscustomobject]@{ FullName = 'System.Management.Automation.Runspaces.VMConnectionInfo' } } -Force
        [pscustomobject]@{ Id = $id; State = 'Opened'; Availability = $(if ($id -eq 12) { 'Busy' } else { 'Available' }); Runspace = [pscustomobject]@{ ConnectionInfo = $connection } }
    }
}
try {
    $global:workerResumes = 0; $global:workerBaselines = 0; $global:workerMalformed = $false
    $r = (& (Join-Path $dir 'start-worker.ps1') -RunId '11111111-1111-4111-8111-111111111111') | ConvertFrom-Json
    Assert ($r.status -ceq 'PASS' -and $global:workerResumes -eq 1 -and $global:workerBaselines -eq 1) 'Original resume/baseline failed.'
    Assert (Test-Path -LiteralPath $r.reportPath) 'Report missing.'
    $global:workerMalformed = $true
    $r = (& (Join-Path $dir 'start-worker.ps1') -RunId '11111111-1111-4111-8111-111111111111') | ConvertFrom-Json
    Assert ($r.status -ceq 'UNVERIFIED' -and $global:workerResumes -eq 1) 'Malformed shape escaped strict validation.'
    function Get-PSSession { }
    $r = (& (Join-Path $dir 'start-worker.ps1') -RunId '11111111-1111-4111-8111-111111111111') | ConvertFrom-Json
    Assert ($r.status -ceq 'NEEDS_HUMAN' -and $global:workerResumes -eq 1) 'Missing session did not stop.'
} finally {
    Get-Module | Where-Object { $_.Path -eq (Join-Path $dir 'host.psm1') } | Remove-Module
    Remove-Item -LiteralPath $fixture -Recurse -Force
    Remove-Variable workerResumes,workerBaselines,workerMalformed -Scope Global
}
'PASS: inert configuration, bundle guards, task refusal/idempotence, wrapper session reuse, original-run resume and strict response handling.'
