# Inert tests of actual operator boundaries. Never run the operator body.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
function Assert($Value, $Message) { if (-not $Value) { throw $Message } }
function Reject([scriptblock]$Body) { $rejected=$false;try { & $Body } catch { $rejected=$true };Assert $rejected 'Expected rejection.' }
$tokens=$null;$errors=$null
$path=Join-Path $PSScriptRoot 'pairing-operator.ps1'
$ast=[Management.Automation.Language.Parser]::ParseFile($path,[ref]$tokens,[ref]$errors)
Assert ($errors.Count -eq 0) 'Operator parse failure.'
foreach($definition in $ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -in @('Save-PairingJson','Save-PairingBytes','Assert-PairingPath','Read-PairingCommand','Read-PairingServer','Assert-PairingResult','Assert-PairingDiagnostic','Guest')},$true)) {
    . ([scriptblock]::Create($definition.Extent.Text))
}
$fixture=[IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) ('skillhold-pairing-operator-'+[guid]::NewGuid().ToString('N'))))
$repository=$fixture
$root=Join-Path $fixture '.artifacts/windows-acceptance'
$null=New-Item -ItemType Directory -Path $root -Force
try {
    $session=[pscustomobject]@{Availability='Available'}
    $module=New-Module -ScriptBlock {
        function Invoke-GuestExchange {param($Session,$Body,$Arguments,$Seconds) @{pairingFailure=$true;code='staging-reparse-point';line=12;category='OperationStopped'}}
    }
    $safeFailure=$false
    try{Guest {throw 'Synthetic body must never execute.'}}catch{$safeFailure=$_.Exception.Message -ceq 'Bounded guest failure: staging-reparse-point; line 12; category OperationStopped'}
    Assert $safeFailure 'Remote dictionary failure was not recognized safely.'
    $id=[guid]::NewGuid().ToString('D')
    $commandPath=Join-Path $root ($id+'.json')
    $command=@{schemaVersion=1;id=$id;action='Preflight';case='';manifestPath=''}
    Save-PairingJson $commandPath $command
    Assert ((Read-PairingCommand $commandPath).action -ceq 'Preflight') 'Valid fixed command rejected.'
    $before=(Get-FileHash -LiteralPath $commandPath).Hash
    Reject { Save-PairingJson $commandPath @{replace='denied'} }
    Assert ((Get-FileHash -LiteralPath $commandPath).Hash -ceq $before) 'Existing evidence changed.'
    $bytesPath=Join-Path $root 'retained-bytes.json'
    $bytes=[Text.Encoding]::UTF8.GetBytes('{"synthetic":true}')
    Save-PairingBytes $bytesPath $bytes
    Save-PairingBytes $bytesPath $bytes
    Reject {Save-PairingBytes $bytesPath ([byte[]]@(1,2,3))}
    Assert ([Convert]::ToBase64String([IO.File]::ReadAllBytes($bytesPath)) -ceq [Convert]::ToBase64String($bytes)) 'Retained bytes changed.'
    $started=[DateTime]::UtcNow.AddSeconds(-2).ToString('o')
    $completed=[DateTime]::UtcNow.AddSeconds(-1).ToString('o')
    $run=@{runId=$id;case='http-unchecked';startedUtc=$started}
    $result=@{schemaVersion=1;runId=$id;scenario='pairing-negative';case='http-unchecked';status='PASS';reason='local-http-refusal-observed';startedUtc=$started;completedUtc=$completed;transitions=@(@{state='local-http-refused';utc=$completed});startup=@{checked=$true;enabled=$true;guidance='choice-available'};observations=@{trayPid=123;agentCount=0;enrollmentCount=0;sessionId=1};cleanupComplete=$true;limits=@('fresh-challenge-unverified')}
    function Parsed($Value){$Value|ConvertTo-Json -Depth 8|ConvertFrom-Json}
    Assert-PairingResult (Parsed $result) $run
    $malformed=$result.Clone();$malformed.extra='synthetic-secret';Reject {Assert-PairingResult (Parsed $malformed) $run}
    $malformed=$result.Clone();$malformed.reason='unlabelled-secret';Reject {Assert-PairingResult (Parsed $malformed) $run}
    $malformed=$result.Clone();$malformed.transitions=@(@{state='unlabelled-code';utc=$completed});Reject {Assert-PairingResult (Parsed $malformed) $run}
    $malformed=$result.Clone();$malformed.startup=@{checked=$true;enabled=$true;guidance='private-text'};Reject {Assert-PairingResult (Parsed $malformed) $run}
    $malformed=$result.Clone();$malformed.observations=@{trayPid='123';agentCount=0;enrollmentCount=0;sessionId=1};Reject {Assert-PairingResult (Parsed $malformed) $run}
    $malformed=$result.Clone();$malformed.limits=@('private-token');Reject {Assert-PairingResult (Parsed $malformed) $run}
    $malformed=$result.Clone();$malformed.completedUtc=[DateTime]::UtcNow.AddDays(1).ToString('o');Reject {Assert-PairingResult (Parsed $malformed) $run}
    $diagnostic=@{schemaVersion=1;sourceEvidence=@{runId=$id;case='http-unchecked'};startedUtc=$started;completedUtc=$completed;status='OBSERVED';reason='tray-already-absent';roots=@();observations=@{trayPresent=$false;scopedAgentCount=0;enrollmentCount=0;inventoryComplete=$true};cleanupComplete=$true}
    Assert-PairingDiagnostic (Parsed $diagnostic) $run
    $bad=$diagnostic.Clone();$bad.reason='private-text';Reject {Assert-PairingDiagnostic (Parsed $bad) $run}
    $bad=$diagnostic.Clone();$bad.observations=@{trayPresent=$false;scopedAgentCount=1;enrollmentCount=0;inventoryComplete=$true};Reject {Assert-PairingDiagnostic (Parsed $bad) $run}
    $bad=$diagnostic.Clone();$bad.roots=@(@{rootName='Skillhold';nativeClass='known-dialog';descendants=@(@{controlType='Text';automationId='other';name='private-code';text=@{kind='other';hresults=@()}})});Reject {Assert-PairingDiagnostic (Parsed $bad) $run}
    $bad=$diagnostic.Clone();$bad.roots=@(@{rootName='Skillhold';nativeClass='known-dialog';descendants=@(@{controlType='Text';automationId='other';name='other';text=@{kind='startup-failure';hresults=@('not-an-hresult')}})});Reject {Assert-PairingDiagnostic (Parsed $bad) $run}
    foreach($action in @('Invoke-Expression','Run;Stop','run','')) {
        $command.action=$action
        [IO.File]::WriteAllText($commandPath,($command|ConvertTo-Json))
        Reject { Read-PairingCommand $commandPath }
    }
    $command.action='Run';$command.case='arbitrary'
    [IO.File]::WriteAllText($commandPath,($command|ConvertTo-Json))
    Reject { Read-PairingCommand $commandPath }
    $command.case='cancel-pending';$command.extra='must not execute'
    [IO.File]::WriteAllText($commandPath,($command|ConvertTo-Json))
    Reject { Read-PairingCommand $commandPath }
    $command.Remove('extra');$command.id=[guid]::NewGuid().ToString('D')
    [IO.File]::WriteAllText($commandPath,($command|ConvertTo-Json))
    Reject { Read-PairingCommand $commandPath }
    [IO.File]::WriteAllText($commandPath,(' ' * 4097))
    Reject { Read-PairingCommand $commandPath }
    function Get-NetIPAddress { param($AddressFamily) [pscustomobject]@{IPAddress='192.0.2.1';InterfaceAlias='vEthernet (synthetic)'} }
    $serverPath=Join-Path $root 'server.json'
    $server=@{schemaVersion=2;url='http://192.0.2.1:51660';status='running';data='new-empty-isolated'}
    [IO.File]::WriteAllText($serverPath,($server|ConvertTo-Json))
    Assert ((Read-PairingServer $serverPath).status -ceq 'running') 'Private Hyper-V server rejected.'
    $writer=[IO.File]::Open($serverPath,[IO.FileMode]::Open,[IO.FileAccess]::Write,[IO.FileShare]::Read)
    try{Assert ((Read-PairingServer $serverPath).status -ceq 'running') 'Live retained-writer manifest could not be read.'}finally{$writer.Dispose()}
    foreach($url in @('http://192.0.2.2:51660','http://192.0.2.1:51660/path','http://user@192.0.2.1:51660','http://192.0.2.1:51660/?q=1','https://192.0.2.1:51660')) {
        $server.url=$url
        [IO.File]::WriteAllText($serverPath,($server|ConvertTo-Json))
        Reject { Read-PairingServer $serverPath }
    }
    $server.url='http://192.0.2.1:51660';$server.status='stopped'
    [IO.File]::WriteAllText($serverPath,($server|ConvertTo-Json))
    Reject { Read-PairingServer $serverPath }
    Reject { Read-PairingServer (Join-Path $root '../server.json') }
    'PASS: actual immutable evidence, fixed-command guards, manifest binding and listener-address guards. No VM, authentication, trust or UI actions.'
} finally {
    $resolved=[IO.Path]::GetFullPath($fixture)
    if (-not $resolved.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()),[StringComparison]::OrdinalIgnoreCase) -or [IO.Path]::GetFileName($resolved) -notlike 'skillhold-pairing-operator-*') { throw 'Fixture cleanup boundary.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
