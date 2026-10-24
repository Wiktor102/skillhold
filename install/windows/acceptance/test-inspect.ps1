# Inert local mocks exercise the actual inspect.ps1 wrapper. No VM or credentials are used.
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$source = Join-Path $PSScriptRoot 'inspect.ps1'
$fixture = Join-Path ([IO.Path]::GetTempPath()) ('skillhold-inspect-' + [guid]::NewGuid().ToString('N'))
$scriptDir = Join-Path $fixture 'install/windows/acceptance'
$reports = Join-Path $fixture '.artifacts/windows-acceptance'
$null = New-Item -ItemType Directory -Path $scriptDir, $reports -Force
Copy-Item -LiteralPath $source -Destination (Join-Path $scriptDir 'inspect.ps1')
function Assert($Condition, $Message) { if (-not $Condition) { throw $Message } }
function Get-PSSession {
    $connection = [pscustomobject]@{ VMGuid = [guid]'3d705911-139f-44e1-909c-94f9786ec130'; Credential = $global:inspectFixtureCredential }
    $connection | Add-Member -MemberType ScriptMethod -Name GetType -Force -Value { [pscustomobject]@{ FullName = 'System.Management.Automation.Runspaces.VMConnectionInfo' } }
    [pscustomobject]@{ Id = 1; State = 'Opened'; Availability = 'Available'; Runspace = [pscustomobject]@{ ConnectionInfo = $connection } }
}
function New-PSSession {
    param($VMId, $Credential)
    $global:inspectFixtureConnections++
    Assert ($VMId -eq [guid]'3d705911-139f-44e1-909c-94f9786ec130') 'Fresh VM binding changed.'
    Assert ([object]::ReferenceEquals($Credential, $global:inspectFixtureCredential)) 'Retained credential was replaced.'
    Get-PSSession
}
function Invoke-Command {
    param($Session, [switch]$AsJob, $ArgumentList, $ScriptBlock)
    Assert $AsJob 'Expected asynchronous invocation.'
    $global:inspectFixtureRemoteScript = $ScriptBlock
    [pscustomobject]@{ State = $(if ($global:inspectFixtureTimeout) { 'Running' } else { 'Completed' }) }
}
function Wait-Job {
    param($Job, $Timeout)
    Assert ($Timeout -eq 15) 'Deadline changed.'
    if (-not $global:inspectFixtureTimeout) { $Job }
}
function Receive-Job {
    param($Job, [switch]$Keep)
    Assert $Keep 'Partial output must be retained.'
    [pscustomobject]@{ diagnosticStage = 'identity'; PSComputerName = 'PRIVATE-SENTINEL' }
    [pscustomobject]@{ diagnosticStage = 'taskquery' }
    [pscustomobject]@{ diagnosticStage = 'PRIVATE-SENTINEL' }
    if (-not $global:inspectFixtureTimeout) {
        [pscustomobject]@{ diagnosticStage = 'final' }
        [pscustomobject]@{ taskPresent = $true; taskState = 'Ready'; taskLastResult = 0; interactive = $true; limited = $true; workerProcesses = @([pscustomobject]@{ processId = 12; sessionId = 1; PSComputerName = 'PRIVATE-SENTINEL' }); files = @(); PSComputerName = 'PRIVATE-SENTINEL' }
    }
}
function Remove-Job { param($Job) $global:inspectFixtureRemoved++ }
function Stop-Job { throw 'Must never cancel a job.' }
try {
    $global:inspectFixtureCredential = $null
    $global:inspectFixtureConnections = 0
    $id = [guid]'11111111-1111-4111-8111-111111111111'
    foreach ($timeoutCase in @($true, $false)) {
        $global:inspectFixtureTimeout = $timeoutCase
        $global:inspectFixtureRemoved = 0
        $json = & (Join-Path $scriptDir 'inspect.ps1') -RunId $id
        $report = $json | ConvertFrom-Json
        Assert ($json -notmatch 'PRIVATE-SENTINEL|PSComputerName') 'Transport/private metadata escaped.'
        Assert ($report.stages[0] -ceq 'identity' -and $report.stages[1] -ceq 'taskquery') 'Partial stages missing.'
        if ($timeoutCase) {
            Assert ($report.failureCode -ceq 'transport-timeout') 'Timeout not reported.'
            Assert ($global:inspectFixtureRemoved -eq 0) 'Running job removed.'
            Assert ($null -eq $report.PSObject.Properties['inspection']) 'Partial data reported as final.'
        } else {
            Assert ($report.inspection.taskPresent -and $report.inspection.workerProcesses[0].processId -eq 12) 'Completed metadata missing.'
            Assert ($global:inspectFixtureRemoved -eq 1) 'Completed job not removed.'
        }
    }
    $report = & (Join-Path $scriptDir 'inspect.ps1') -RunId $id -FreshSession | ConvertFrom-Json
    Assert ($report.status -ceq 'NEEDS_HUMAN' -and $report.failureCode -ceq 'retained-credential-unavailable') 'Missing credential gate failed.'
    Assert (@(Get-ChildItem -LiteralPath $reports).Count -eq 3) 'Reports were overwritten.'
    Assert ($global:inspectFixtureConnections -eq 0) 'Missing credential attempted connection.'
    # An empty synthetic SecureString is held only by the mock. No authentication occurs.
    $global:inspectFixtureCredential = [Management.Automation.PSCredential]::new('synthetic', [Security.SecureString]::new())
    $report = & (Join-Path $scriptDir 'inspect.ps1') -RunId $id -FreshSession | ConvertFrom-Json
    Assert ($global:inspectFixtureConnections -eq 1 -and $report.inspection.taskPresent) 'Fresh connection must occur exactly once.'
    $tokens = $null; $parseErrors = $null
    $null = [Management.Automation.Language.Parser]::ParseFile($source, [ref]$tokens, [ref]$parseErrors)
    Assert ($parseErrors.Count -eq 0) 'Script parse failed.'
    $body = $global:inspectFixtureRemoteScript.ToString()
    foreach ($stage in @('identity','taskquery','taskinfo','processquery','runfiles','final')) {
        Assert ($body.Contains("diagnosticStage = '$stage'")) "Missing stage $stage."
    }
    'PASS: timeout partial output, completed report, missing credential gate, unique reports and parser.'
} finally {
    # Only this test's newly created temporary fixture is removed.
    $resolved = [IO.Path]::GetFullPath($fixture)
    $temporaryRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
    if (-not $resolved.StartsWith($temporaryRoot, [StringComparison]::OrdinalIgnoreCase) -or
        ((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe fixture cleanup path.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
    Remove-Variable inspectFixtureCredential, inspectFixtureConnections, inspectFixtureTimeout, inspectFixtureRemoved, inspectFixtureRemoteScript -Scope Global -ErrorAction SilentlyContinue
}
