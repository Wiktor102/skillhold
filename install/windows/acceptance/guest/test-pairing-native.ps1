param()
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'
$source=Join-Path $PSScriptRoot 'pairing-native.ps1'
$tokens=$null;$errors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($source,[ref]$tokens,[ref]$errors)
if($errors.Count){throw 'Runner parse failed.'}
$names=@('Assert-PairingPath','Read-PairingRequest','Get-PairingState','Get-StartupGuidance','Test-PairingCleanup','Get-PairingEnrollmentCount')
foreach($name in $names){
    $node=$ast.Find({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -eq $name},$true)
    . ([scriptblock]::Create($node.Extent.Text))
}
$count=0
function Check([bool]$Value){if(-not $Value){throw ('Assertion failed after '+$script:count)};$script:count++}
function Reject([scriptblock]$Action){$rejected=$false;try{& $Action | Out-Null}catch{$rejected=$true};Check $rejected}
# Synthetic status text is passed only to the real classifier. No UIA, process,
# guest transport, installed package or native desktop API is invoked here.
Check ((Get-PairingState ('Approval code: SYNTHETIC-ONLY'+[Environment]::NewLine+'Sign in to the dashboard and approve this computer. You can approve on another device. Waiting for approval'+[char]0x2026)) -ceq 'approval-waiting')
Check ((Get-PairingState 'Approval code: SYNTHETIC-ONLY') -ceq 'unrecognized')
Check ((Get-PairingState 'arbitrary private text') -ceq 'unrecognized')
Check ((Get-PairingState 'Pairing expired. Start again to request a new code.') -ceq 'ui-expired')
Check ((Get-PairingState 'Pairing cancelled or timed out. Select Pair this computer to try again.') -ceq 'cancelled-or-timeout')
Check ((Get-PairingState 'Enter an HTTPS server address without a path. HTTP requires the Development checkbox.') -ceq 'local-http-refused')
Check ((Get-StartupGuidance 'arbitrary private text') -ceq 'unrecognized')
Check ((Get-StartupGuidance 'Start at sign-in is enabled.') -ceq 'enabled')
Check (Test-PairingCleanup $true $false 0 0 $true)
Check (-not (Test-PairingCleanup $true $false 1 0 $true))
Check (-not (Test-PairingCleanup $true $false 0 1 $true))
Check (-not (Test-PairingCleanup $true $false 0 0 $false))
Check (-not (Test-PairingCleanup $true $true 0 0 $true))
Check (-not (Test-PairingCleanup $false $false 0 0 $true))
Reject {Assert-PairingPath 'C:\safe\..\escape'}
Reject {Assert-PairingPath '\\server\share'}
Reject {Assert-PairingPath 'C:\safe:stream'}
Reject {Assert-PairingPath 'C:\safe"argument'}
$scratch=Join-Path ([IO.Path]::GetTempPath()) ('pairing-native-tests-'+[guid]::NewGuid().ToString('N'))
$null=New-Item -ItemType Directory -Path $scratch
$request=Join-Path $scratch 'request.json'
$run='00000000-0000-4000-8000-000000000001'
$root='C:\SkillholdAcceptance\pairing\'+$run
$output=$root+'\result.json'
$fixture=@{schemaVersion=1;runId=$run;scenario='pairing-negative';case='http-unchecked';serverUri='http://192.0.2.1:51660/';timeoutSeconds=60;executable=$root+'\package\Skillhold.Tray.exe';configRoot=$root+'\config';dataRoot=$root+'\data'}
# Virtual filesystem metadata for the approved guest paths. The actual JSON
# reader still reads a disposable file; no acceptance directories are created.
function Test-Path {
    param([string]$LiteralPath,[string]$PathType,[string]$ErrorAction)
    if($LiteralPath.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)){
        if($LiteralPath -eq $output -or $LiteralPath -eq ($output+'.tmp')){return $false}
        return $true
    }
    if($PathType){return Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath -PathType $PathType}
    return Microsoft.PowerShell.Management\Test-Path -LiteralPath $LiteralPath
}
function Get-Item {
    param([string]$LiteralPath,[switch]$Force)
    if($LiteralPath.StartsWith($root,[StringComparison]::OrdinalIgnoreCase)){return [pscustomobject]@{Attributes=[IO.FileAttributes]::Directory}}
    return Microsoft.PowerShell.Management\Get-Item -LiteralPath $LiteralPath -Force:$Force
}
function Write-Fixture($Object){[IO.File]::WriteAllText($request,($Object|ConvertTo-Json -Compress),[Text.UTF8Encoding]::new($false))}
try{
    function Get-ChildItem {
        [CmdletBinding()]param($LiteralPath,$Filter,[switch]$File)
        Write-Error 'Synthetic enumeration denial.'
    }
    Reject {Get-PairingEnrollmentCount ($root+'\config')}
    Remove-Item Function:\Get-ChildItem
    Write-Fixture $fixture
    Check ((Read-PairingRequest $request $output).runId -ceq $run)
    foreach($change in @(
        @{key='schemaVersion';value='1'},@{key='scenario';value='native-smoke'},
        @{key='case';value='arbitrary'},@{key='timeoutSeconds';value=1051},
        @{key='timeoutSeconds';value=60.5},@{key='serverUri';value='http://example.invalid/'},
        @{key='serverUri';value='http://192.0.2.1/path'},@{key='serverUri';value='http://192.0.2.1/?q=x'},
        @{key='serverUri';value='http://user@192.0.2.1/'},@{key='serverUri';value='https://192.0.2.1/'},
        @{key='configRoot';value='C:\other\config'},@{key='dataRoot';value=$root+'\data\..\escape'},
        @{key='executable';value=$root+'\package\arbitrary.exe'}
    )){
        $copy=$fixture.Clone();$copy[$change.key]=$change.value;Write-Fixture $copy
        Reject {Read-PairingRequest $request $output}
    }
    $copy=$fixture.Clone();$copy.extra='forbidden';Write-Fixture $copy;Reject {Read-PairingRequest $request $output}
    Write-Fixture $fixture;Reject {Read-PairingRequest $request ($root+'\other.json')}
    $json=[IO.File]::ReadAllText($request)
    [IO.File]::WriteAllText($request,($json.TrimEnd('}')+',"schemaVersion":1}'));Reject {Read-PairingRequest $request $output}
    [IO.File]::WriteAllText($request,('x'*16385));Reject {Read-PairingRequest $request $output}
    $copy=$fixture.Clone();$copy.case='attempt-timeout';$copy.timeoutSeconds=900;Write-Fixture $copy;Reject {Read-PairingRequest $request $output}
    $copy.timeoutSeconds=1050;Write-Fixture $copy;Check ((Read-PairingRequest $request $output).timeoutSeconds -eq 1050)
    # Compile the actual native helper against inbox .NET without calling it.
    $native=$ast.Find({param($n) $n -is [Management.Automation.Language.StringConstantExpressionAst] -and $n.Value.StartsWith('using System;')},$true)
    Add-Type -TypeDefinition $native.Value
    Check ($null -ne ('PairingDesktop' -as [type]))
    Write-Output ('PASS: '+$count+' parser, guard, classifier and native-helper compilation assertions; no UI launched.')
}finally{
    Remove-Item Function:\Test-Path,Function:\Get-Item
    # Only the exact freshly created scratch directory is removed.
    if([IO.Path]::GetFullPath($scratch).StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase)){
        Remove-Item -LiteralPath $scratch -Recurse -Force
    }
}
