param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
# Source-only tests: extract pure functions. Never execute either entry point,
# UIA, CIM, native APIs, package operations or the guest diagnostic.
$tokens=$null;$errors=$null
$source=Join-Path $PSScriptRoot 'pairing-inspect.ps1'
$ast=[Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Diagnostic parse failed.'}
foreach($name in @('Get-InspectLabel','Get-InspectId','Get-InspectText','Test-InspectCleanup','Test-InspectCommandLine')) {
    $node=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name},$true)
    if($null -eq $node){throw 'Helper absent.'}
    . ([scriptblock]::Create($node.Extent.Text))
}
$fixture=[Management.Automation.Language.Parser]::ParseFile((Join-Path $PSScriptRoot 'pairing-native.ps1'),[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Fixture parse failed.'}
$node=$fixture.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq 'Get-PairingState'},$true)
. ([scriptblock]::Create($node.Extent.Text))
$count=0
function Check([bool]$Value){if(-not $Value){throw ('Assertion failed after '+$script:count)};$script:count++}
foreach($id in @('Server','Http','Pair','Cancel','Status','Startup','StartupGuidance','Open')){Check ((Get-InspectId $id) -ceq $id)}
foreach($value in @('private-synthetic','server','','Approval code: SYNTHETIC')) {
    Check ((Get-InspectLabel $value) -ceq 'other')
    Check ((Get-InspectId $value) -ceq 'other')
    $mapped=Get-InspectText $value
    Check ($mapped.kind -ceq 'other' -and $mapped.hresults.Count -eq 0)
}
Check ((Get-InspectLabel 'OK') -ceq 'ok')
Check ((Get-InspectLabel 'Quit tray') -ceq 'quit')
$prefix='Skillhold could not start. Saved enrollment was preserved.'
$failure=Get-InspectText ($prefix+' private-synthetic 0x80004005 0x123456789 0x1234567 0xAABBCCDD')
Check ($failure.kind -ceq 'startup-failure')
Check (($failure.hresults -join ',') -ceq '0x80004005,0xAABBCCDD')
Check ((Get-InspectText ('other '+$prefix+' 0x80004005')).kind -ceq 'other')
$many=Get-InspectText ($prefix+(' 0x80004005'*20))
Check ($many.hresults.Count -eq 8)
$waiting='Approval code: SYNTHETIC-PRIVATE'+[Environment]::NewLine+'Sign in to the dashboard and approve this computer. You can approve on another device. Waiting for approval'+[char]0x2026
$mapped=Get-InspectText $waiting
Check ($mapped.kind -ceq 'approval-waiting' -and $mapped.hresults.Count -eq 0)
Check (($mapped|ConvertTo-Json) -notmatch 'SYNTHETIC')
$config='C:\SkillholdAcceptance\pairing\00000000-0000-4000-8000-000000000001\config'
Check (Test-InspectCommandLine ('tray --config-root "'+$config+'" --data-root ignored') $config)
Check (Test-InspectCommandLine ('tray --config-root '+$config) $config)
Check (-not (Test-InspectCommandLine ('tray --config-root '+$config+'-other') $config))
Check (-not (Test-InspectCommandLine ('tray --data-root '+$config) $config))
Check (-not (Test-InspectCommandLine '' $config))
Check (Test-InspectCleanup $true $false 0 0 $true)
Check (-not (Test-InspectCleanup $false $false 0 0 $true))
Check (-not (Test-InspectCleanup $true $true 0 0 $true))
Check (-not (Test-InspectCleanup $true $false 1 0 $true))
Check (-not (Test-InspectCleanup $true $false 0 1 $true))
Check (-not (Test-InspectCleanup $true $false 0 0 $false))
$text=[IO.File]::ReadAllText($source)
Check ($text.Contains("'\request.json'"))
Check ($text.Contains('.Replace("''\result.json''","''\diagnostic.json''")'))
Check ($text.Contains('90000'))
Check ($text.Contains('0x8001,[IntPtr]::new(-1),[IntPtr]::new(0x007B)'))
$commands=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.CommandAst]},$true) | ForEach-Object {$_.GetCommandName()})
foreach($forbidden in @('Start-Process','Stop-Process','taskkill','Invoke-Expression','Get-Credential','Start-Transcript')){Check ($forbidden -notin $commands)}
Write-Output ('PASS: '+$count+' source-only diagnostic checks.')
