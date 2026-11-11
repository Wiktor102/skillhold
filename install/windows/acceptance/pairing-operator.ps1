# Dedicated elevated host console. Credentials remain only in this process.
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][guid]$OperatorId,
    [Management.Automation.PSCredential]$GuestCredential,
    [ValidateRange(60,7200)][int]$LifetimeSeconds = 3600
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$root = Join-Path $repository ('.artifacts/windows-acceptance/pairing/' + $OperatorId.ToString('D'))
$vmId = [guid]'3d705911-139f-44e1-909c-94f9786ec130'
$packagePath = 'F:\2026\sh24rem-1023\accepted-product-1.7.0.8.msix'
$certificatePath = 'F:\2026\sh24rem-1023\public-development.cer'
$expectedPackageHash = 'A1E94BD999FC6AC2EE708C7ED62EA5C71E9441AE17F58D4D1A6B799695A3124B'
$session = $null
$active = $null
$installed = $null
$owner = $null
$owned = $false
$step = 'host-preflight'
function Save-PairingJson($Path, $Value) {
    Assert-PairingPath $Path
    $temporary = $Path + '.' + [guid]::NewGuid().ToString('N') + '.tmp'
    try {
        [IO.File]::WriteAllText($temporary, ($Value | ConvertTo-Json -Depth 12), [Text.UTF8Encoding]::new($false))
        [IO.File]::Move($temporary, $Path)
    } finally { if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force } }
}
function Save-PairingBytes($Path, [byte[]]$Bytes) {
    Assert-PairingPath $Path
    if (Test-Path -LiteralPath $Path) {
        $existing=[IO.File]::ReadAllBytes($Path)
        if ($existing.Length -ne $Bytes.Length -or [Convert]::ToBase64String($existing) -cne [Convert]::ToBase64String($Bytes)) { throw 'Immutable bytes changed.' }
        return
    }
    $temporary=$Path+'.'+[guid]::NewGuid().ToString('N')+'.tmp'
    try { [IO.File]::WriteAllBytes($temporary,$Bytes);[IO.File]::Move($temporary,$Path) }
    finally { if(Test-Path -LiteralPath $temporary){Remove-Item -LiteralPath $temporary -Force} }
}
function Guest([scriptblock]$Body, [array]$Arguments = @(), [int]$Seconds = 20) {
    if($session.Availability.ToString() -ne 'Available'){
        # A timed-out deployment may still own its old transport. Inspection uses
        # a fresh Direct session with the already retained private credential.
        $script:session=New-PSSession -VMId $vmId -Credential $session.Runspace.ConnectionInfo.Credential
    }
    $wrapper={
        param($envelope)
        try {
        function Assert-GuestPairingAncestors([string]$Path) {
            $cursor=[IO.Path]::GetFullPath($Path)
            if ($cursor -ine 'C:\SkillholdAcceptance' -and -not $cursor.StartsWith('C:\SkillholdAcceptance\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Guest path boundary.' }
            while($cursor){
                if((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)){throw 'Guest reparse ancestor.'}
                $cursor=[IO.Path]::GetDirectoryName($cursor)
            }
        }
        Assert-GuestPairingAncestors 'C:\SkillholdAcceptance\pairing'
        $ownerPath='C:\SkillholdAcceptance\owner.json'
        Assert-GuestPairingAncestors $ownerPath
        $guestOwner=[IO.File]::ReadAllText($ownerPath)|ConvertFrom-Json
        $currentSid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        if($guestOwner.guestUserSid -cne $currentSid){throw 'Guest staging owner.'}
        $acl=Get-Acl -LiteralPath 'C:\SkillholdAcceptance'
        if(-not $acl.AreAccessRulesProtected){throw 'Guest staging ACL.'}
        foreach($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){
            $writeRights=[Security.AccessControl.FileSystemRights]::Write -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
            if($rule.AccessControlType -eq [Security.AccessControl.AccessControlType]::Allow -and $rule.IdentityReference.Value -notin @($currentSid,'S-1-5-32-544','S-1-5-18') -and ($rule.FileSystemRights -band $writeRights)){throw 'Guest staging ACL principal.'}
        }
        $callArgs=@($envelope.arguments)
        & ([scriptblock]::Create($envelope.body)) @callArgs
        } catch {
            $code='guest-operation-failed'
            foreach($entry in @(@('Guest staging ACL principal.','staging-writable-by-other-principal'),@('Guest staging ACL.','staging-acl-inherited'),@('Guest staging owner.','staging-owner-mismatch'),@('Guest reparse ancestor.','staging-reparse-point'),@('Guest identity/interactive user.','interactive-user-unavailable'))){if($_.Exception.Message.Contains($entry[0])){$code=$entry[1];break}}
            @{pairingFailure=$true;code=$code;line=$_.InvocationInfo.ScriptLineNumber;category=$_.CategoryInfo.Category.ToString()}
        }
    }
    $envelope=@{body=$Body.ToString();arguments=$Arguments}
    $value=& $module { param($s,$b,$a,$t) Invoke-GuestExchange $s $b $a $t } $session $wrapper @($envelope) $Seconds
    if($value -is [Collections.IDictionary] -and $value.Contains('pairingFailure') -and $value.pairingFailure){throw ('Bounded guest failure: '+$value.code+'; line '+$value.line+'; category '+$value.category)}
    return $value
}
function Assert-PairingPath($Path) {
    $cursor = [IO.Path]::GetFullPath($Path)
    while ($cursor) {
        if ((Test-Path -LiteralPath $cursor) -and ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Unsafe path.' }
        $cursor = [IO.Path]::GetDirectoryName($cursor)
    }
}
function Read-PairingCommand($Path) {
    Assert-PairingPath $Path
    if ((Get-Item -LiteralPath $Path).Length -gt 4096) { throw 'Command size.' }
    $command = [IO.File]::ReadAllText($Path) | ConvertFrom-Json
    $fields = @('schemaVersion','id','action','case','manifestPath')
    if (@($command.PSObject.Properties).Count -ne $fields.Count -or @($command.PSObject.Properties.Name | Where-Object { $_ -cnotin $fields }).Count) { throw 'Command fields.' }
    if ($command.schemaVersion -ne 1 -or $command.id -cnotmatch '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$' -or
        [IO.Path]::GetFileNameWithoutExtension($Path) -cne $command.id -or $command.action -cnotin @('Preflight','Inspect','Install','RecoverInstall','Run','Collect','Diagnose','CollectDiagnostic','Restart','Stop') -or
        $command.case -cnotin @('','http-unchecked','production-http','cancel-pending','server-expiry','attempt-timeout') -or $command.manifestPath -isnot [string]) { throw 'Command values.' }
    return $command
}
function Read-PairingServer($Path) {
    Assert-PairingPath $Path
    $full = [IO.Path]::GetFullPath($Path)
    if ([IO.Path]::GetDirectoryName($full) -ine (Join-Path $repository '.artifacts/windows-acceptance') -or [IO.Path]::GetExtension($full) -ine '.json' -or (Get-Item -LiteralPath $full).Length -gt 16384) { throw 'Server manifest path.' }
    # The fixture retains its manifest writer. Readers must permit that writer's
    # existing access, rather than using ReadAllText's read-only sharing mode.
    $stream=[IO.File]::Open($full,[IO.FileMode]::Open,[IO.FileAccess]::Read,[IO.FileShare]::ReadWrite)
    $memory=[IO.MemoryStream]::new()
    try{$stream.CopyTo($memory);$bytes=$memory.ToArray();$server=[Text.Encoding]::UTF8.GetString($bytes)|ConvertFrom-Json}finally{$memory.Dispose();$stream.Dispose()}
    $hasher=[Security.Cryptography.SHA256]::Create()
    try{$manifestHash=[BitConverter]::ToString($hasher.ComputeHash($bytes)).Replace('-','')}finally{$hasher.Dispose()}
    $server|Add-Member -MemberType NoteProperty -Name manifestSha256 -Value $manifestHash
    $uri = [uri]$server.url
    if ($server.schemaVersion -ne 2 -or $server.status -cne 'running' -or $server.data -cne 'new-empty-isolated' -or
        $uri.Scheme -cne 'http' -or $uri.AbsolutePath -cne '/' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or
        @((Get-NetIPAddress -AddressFamily IPv4) | Where-Object { $_.IPAddress -eq $uri.Host -and $_.InterfaceAlias -like 'vEthernet*' }).Count -ne 1) { throw 'Server identity.' }
    return $server
}
function Assert-PairingResult($Result, $Run) {
    function Fields($Value, [string[]]$Expected) {
        if($null -eq $Value -or @($Value.PSObject.Properties).Count -ne $Expected.Count -or @($Value.PSObject.Properties.Name|Where-Object{$_ -cnotin $Expected}).Count){throw 'Result fields.'}
    }
    Fields $Result @('schemaVersion','runId','scenario','case','status','reason','startedUtc','completedUtc','transitions','startup','observations','cleanupComplete','limits')
    $reasons=@('incomplete','matching-unlocked-interactive-session-required','desktop-locked','local-http-refusal-observed','api-400-https-required-needs-independent-evidence','retry-wait-observed-fresh-challenge-not-independently-proved','ui-expiry-observed-server-enforcement-unverified','attempt-ended-before-fifteen-minutes','fifteen-minute-ui-timeout-observed','native-operation-incomplete','total-deadline-exceeded','owner-remains-operator-cleanup-required','unexpected-enrollment-file','unexpected-scoped-agent','final-inventory-incomplete')
    if($Result.schemaVersion -ne 1 -or $Result.runId -cne $Run.runId -or $Result.case -cne $Run.case -or $Result.scenario -cne 'pairing-negative' -or
        $Result.status -cnotin @('PASS','FAIL','UNVERIFIED','NEEDS_HUMAN') -or $Result.reason -cnotin $reasons -or $Result.cleanupComplete -isnot [bool]){throw 'Result values.'}
    $start=[DateTimeOffset]::ParseExact($Result.startedUtc,'o',[Globalization.CultureInfo]::InvariantCulture)
    $end=[DateTimeOffset]::ParseExact($Result.completedUtc,'o',[Globalization.CultureInfo]::InvariantCulture)
    if($end -lt $start -or $start -lt [DateTimeOffset]::Parse($Run.startedUtc).AddSeconds(-10) -or $end -gt [DateTimeOffset]::UtcNow.AddSeconds(10)){throw 'Result timestamps.'}
    if($Result.transitions -isnot [array] -or $Result.transitions.Count -gt 64){throw 'Transition count.'}
    $previous=$start
    foreach($transition in $Result.transitions){
        Fields $transition @('state','utc')
        if($transition.state -cnotin @('owned-pairing-window','pair-invoked','local-http-refused','approval-waiting','cancelled-or-timeout','ui-expired','development-bootstrap-refused','api-error-visible','empty','unrecognized','cancel-invoked','same-owner-reopened','retry-approval-waiting','retry-cancelled')){throw 'Transition vocabulary.'}
        $at=[DateTimeOffset]::ParseExact($transition.utc,'o',[Globalization.CultureInfo]::InvariantCulture)
        if($at -lt $previous -or $at -gt $end){throw 'Transition order.'};$previous=$at
    }
    Fields $Result.startup @('checked','enabled','guidance')
    if($Result.startup.checked -isnot [bool] -or $Result.startup.enabled -isnot [bool] -or $Result.startup.guidance -cnotin @('enabled','choice-available','windows-settings','disabled-policy','enabled-policy','read-failed','unrecognized')){throw 'Startup observation.'}
    Fields $Result.observations @('trayPid','agentCount','enrollmentCount','sessionId')
    foreach($field in @('trayPid','agentCount','enrollmentCount','sessionId')){
        $value=$Result.observations.$field
        if(($value -isnot [int] -and $value -isnot [long]) -or $value -lt 0 -or $value -gt [int]::MaxValue){throw 'Observation values.'}
    }
    if($Result.cleanupComplete -and ($Result.observations.agentCount -ne 0 -or $Result.observations.enrollmentCount -ne 0)){throw 'Cleanup contradicted by inventory.'}
    if($Result.limits -isnot [array] -or $Result.limits.Count -gt 3){throw 'Limit count.'}
    foreach($limit in $Result.limits){if($limit -cnotin @('ui-only-server-enforcement-unverified','fresh-challenge-unverified','installed-package-source-unverified')){throw 'Limit vocabulary.'}}
}
function Assert-PairingDiagnostic($Result,$Run) {
    function Fields($Value,[string[]]$Expected){if($null -eq $Value -or @($Value.PSObject.Properties).Count -ne $Expected.Count -or @($Value.PSObject.Properties.Name|Where-Object{$_ -cnotin $Expected}).Count){throw 'Diagnostic fields.'}}
    Fields $Result @('schemaVersion','sourceEvidence','startedUtc','completedUtc','status','reason','roots','observations','cleanupComplete')
    Fields $Result.sourceEvidence @('runId','case')
    if($Result.schemaVersion -ne 1 -or $Result.sourceEvidence.runId -cne $Run.runId -or $Result.sourceEvidence.case -cne $Run.case -or $Result.status -cnotin @('OBSERVED','UNVERIFIED','NEEDS_HUMAN') -or $Result.cleanupComplete -isnot [bool] -or $Result.reason -cnotin @('inspection-incomplete','matching-unlocked-interactive-session-required','desktop-busy','tray-already-absent','desktop-locked','owned-roots-observed','cleanup-incomplete','owner-or-scoped-state-remains','inventory-incomplete')){throw 'Diagnostic values.'}
    $start=[DateTimeOffset]::ParseExact($Result.startedUtc,'o',[Globalization.CultureInfo]::InvariantCulture)
    $end=[DateTimeOffset]::ParseExact($Result.completedUtc,'o',[Globalization.CultureInfo]::InvariantCulture)
    if($end -lt $start -or $end -gt [DateTimeOffset]::UtcNow.AddSeconds(10) -or $start -lt [DateTimeOffset]::Parse($Run.startedUtc).AddSeconds(-10)){throw 'Diagnostic times.'}
    if($Result.roots -isnot [array] -or $Result.roots.Count -gt 16){throw 'Diagnostic roots.'}
    foreach($window in $Result.roots){
        Fields $window @('rootName','nativeClass','descendants')
        if($window.rootName -cnotin @('setup','Skillhold','other') -or $window.nativeClass -cnotin @('known-dialog','WinUI','other') -or $window.descendants -isnot [array] -or $window.descendants.Count -gt 128){throw 'Diagnostic window.'}
        foreach($element in $window.descendants){
            Fields $element @('controlType','automationId','name','text')
            if($element.controlType -cnotin @('Button','Text','Edit','CheckBox','Window','Pane','Menu','MenuItem','Group','TitleBar','other') -or $element.automationId -cnotin @('Server','Http','Pair','Cancel','Status','Startup','StartupGuidance','Open','other') -or $element.name -cnotin @('ok','cancel','pair','open','startup','http','quit','other')){throw 'Diagnostic element.'}
            Fields $element.text @('kind','hresults')
            if($element.text.kind -cnotin @('startup-failure','approval-waiting','other') -or $element.text.hresults -isnot [array] -or $element.text.hresults.Count -gt 8){throw 'Diagnostic text.'}
            foreach($code in $element.text.hresults){if($code -isnot [string] -or $code -cnotmatch '^0x[A-F0-9]{8}$'){throw 'Diagnostic code.'}}
        }
    }
    Fields $Result.observations @('trayPresent','scopedAgentCount','enrollmentCount','inventoryComplete')
    if($Result.observations.trayPresent -isnot [bool] -or $Result.observations.inventoryComplete -isnot [bool]){throw 'Diagnostic inventory.'}
    foreach($field in @('scopedAgentCount','enrollmentCount')){if(($Result.observations.$field -isnot [int] -and $Result.observations.$field -isnot [long]) -or $Result.observations.$field -lt 0 -or $Result.observations.$field -gt [int]::MaxValue){throw 'Diagnostic count.'}}
    if($Result.cleanupComplete -and ($Result.observations.trayPresent -or -not $Result.observations.inventoryComplete -or $Result.observations.scopedAgentCount -ne 0 -or $Result.observations.enrollmentCount -ne 0)){throw 'Diagnostic cleanup contradiction.'}
}
try {
    if ($PSVersionTable.PSEdition -cne 'Desktop' -or $PSVersionTable.PSVersion.Major -ne 5 -or $PSVersionTable.PSVersion.Minor -ne 1) { throw 'Use Windows PowerShell 5.1.' }
    $principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Operator elevation required.' }
    Assert-PairingPath $root
    $null = New-Item -ItemType Directory -Path $root -Force
    $acl = New-Object Security.AccessControl.DirectorySecurity
    $acl.SetAccessRuleProtection($true, $false)
    foreach ($sid in @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-32-544','S-1-5-18')) {
        $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid), 'FullControl', 'ContainerInherit,ObjectInherit', 'None', 'Allow'))
    }
    Set-Acl -LiteralPath $root -AclObject $acl
    Assert-PairingPath (Join-Path $root 'commands')
    Assert-PairingPath (Join-Path $root 'responses')
    $null = New-Item -ItemType Directory -Path (Join-Path $root 'commands'),(Join-Path $root 'responses') -Force
    $owner = [Threading.Mutex]::new($false,'Local\SkillholdPairingHostOperator')
    try { $owned = $owner.WaitOne(0) } catch [Threading.AbandonedMutexException] { $owned = $true }
    if (-not $owned) { throw 'Another host operator owns pairing.' }
    $pairingBase=Split-Path -Parent $root
    $pendingPath=Join-Path $root 'pending.json'
    foreach($directory in @(Get-ChildItem -LiteralPath $pairingBase -Directory)) {
        $pending=Join-Path $directory.FullName 'pending.json'
        Assert-PairingPath $pending
        if((Test-Path -LiteralPath $pending) -and $pending -ine $pendingPath){throw 'Another operator has an unresolved native run.'}
    }
    if(Test-Path -LiteralPath $pendingPath){
        if((Get-Item -LiteralPath $pendingPath).Length -gt 8192){throw 'Pending record size.'}
        $active=[IO.File]::ReadAllText($pendingPath)|ConvertFrom-Json
        if($active.runId -cnotmatch '^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$' -or $active.runRoot -cne ('C:\SkillholdAcceptance\pairing\'+$active.runId)){throw 'Pending run identity.'}
    }
    $vm = Get-VM -Id $vmId
    if ($vm.Name -cne 'Skillhold-PR24-W11' -or $vm.State.ToString() -cne 'Running') { throw 'VM identity/state.' }
    $snapshots = @(Get-VMSnapshot -VM $vm)
    if (@($snapshots | Where-Object { $_.Id -eq [guid]'582dc067-af37-49d2-8af6-ec9f8773d0fb' -and $_.Name -ceq 'automation-ready-product-absent' }).Count -ne 1) { throw 'Checkpoint identity.' }
    $module = Import-Module (Join-Path $PSScriptRoot 'host.psm1') -Force -PassThru
    $step = 'credential-entry'
    if ($null -eq $GuestCredential) { $GuestCredential = Get-Credential -UserName agent -Message 'Dedicated disposable guest only. This console retains the Direct session; credentials are never saved.' }
    if ($null -eq $GuestCredential -or $GuestCredential.Password.Length -eq 0) { throw 'Nonempty guest credential required.' }
    $step = 'connect'
    $session = New-PSSession -VMId $vmId -Credential $GuestCredential
    $GuestCredential = $null
    $step = 'guest-identity'
    $identity = & $module { param($s) Invoke-GuestExchange $s {
        try {
        $computer = Get-CimInstance Win32_ComputerSystem
        $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $owners=@(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | ForEach-Object {Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid})
        @{ sid=$sid;sessionUserPresent=($computer.Model -ceq 'Virtual Machine' -and $computer.Manufacturer -ceq 'Microsoft Corporation' -and $env:USERNAME -ieq 'agent' -and @($owners|Where-Object{$_.Sid -ceq $sid}).Count -gt 0);failureCode='none' }
        }catch{ @{sid='';sessionUserPresent=$false;failureCode='identity-inspection-failed';line=$_.InvocationInfo.ScriptLineNumber;category=$_.CategoryInfo.Category.ToString()} }
    } @() 20 } $session
    $guestSid = [string]$identity.sid
    if ($guestSid -notmatch '^S-1-5-21-\d+-\d+-\d+-\d+$' -or -not $identity.sessionUserPresent) { throw 'Guest identity/interactive user.' }
    $installationPath=Join-Path $root 'installation.json'
    Assert-PairingPath $installationPath
    if(Test-Path -LiteralPath $installationPath){
        if((Get-Item -LiteralPath $installationPath).Length -gt 8192){throw 'Installation metadata size.'}
        $savedInstallation=[IO.File]::ReadAllText($installationPath)|ConvertFrom-Json
        $installed=Guest {
            param($expected)
            $package=Get-AppxPackage -Name Skillhold.Development
            $runner='C:\SkillholdAcceptance\pairing\fixtures\pairing-native.ps1'
            Assert-GuestPairingAncestors $runner
            if($null -eq $package -or $package.PackageFullName -cne $expected.packageFullName -or $package.InstallLocation -cne $expected.installLocation -or $expected.executable -cne (Join-Path $package.InstallLocation 'Skillhold.Tray.exe') -or (Get-FileHash -LiteralPath $runner).Hash -cne $expected.runnerSha256){throw 'Installation recovery binding.'}
            @{packageFullName=$package.PackageFullName;installLocation=$package.InstallLocation;version=$package.Version.ToString();executable=$expected.executable;signerThumbprint=$expected.signerThumbprint;runnerSha256=$expected.runnerSha256}
        } @($savedInstallation)
    }
    $connection=@{ schemaVersion=1; status='READY'; vmGuid=$vmId.ToString('D'); operatorPid=$PID; connectedUtc=[DateTime]::UtcNow.ToString('o'); checkpointId='582dc067-af37-49d2-8af6-ec9f8773d0fb'; parentSnapshotId=$(if ($vm.PSObject.Properties['ParentSnapshotId']) { [string]$vm.ParentSnapshotId } else { $null }); credentialStorage='process-only' }
    Save-PairingJson (Join-Path $root ('connection-'+[guid]::NewGuid().ToString('D')+'.json')) $connection
    if(-not(Test-Path -LiteralPath (Join-Path $root 'ready.json'))){Save-PairingJson (Join-Path $root 'ready.json') $connection}
    Write-Host 'Pairing operator connected. Leave this dedicated console open. No overlapping guest input during native cases.'
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $stop = $false
    while (-not $stop -and $clock.Elapsed.TotalSeconds -lt $LifetimeSeconds) {
        foreach ($file in @(Get-ChildItem -LiteralPath (Join-Path $root 'commands') -File -Filter '*.json' | Sort-Object LastWriteTimeUtc)) {
            $responsePath = Join-Path $root ('responses/' + $file.Name)
            Assert-PairingPath $responsePath
            if (Test-Path -LiteralPath $responsePath) { continue }
            $answer = [ordered]@{ schemaVersion=1; status='UNVERIFIED'; action='invalid'; collectedUtc=[DateTime]::UtcNow.ToString('o'); reason='Command could not complete.' }
            try {
                $command = Read-PairingCommand $file.FullName
                $answer.action = $command.action
                $answer.id = $command.id
                switch ($command.action) {
                    'Inspect' {
                        $diagnostic=& $module {param($s) Invoke-GuestExchange $s {
                            $base='C:\SkillholdAcceptance'
                            $reparse=0
                            foreach($path in @('C:\',$base)) {if((Get-Item -LiteralPath $path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint){$reparse++}}
                            $acl=Get-Acl -LiteralPath $base
                            $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
                            $foreignWrite=0
                            $write=[Security.AccessControl.FileSystemRights]::Write -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles
                            foreach($rule in $acl.GetAccessRules($true,$true,[Security.Principal.SecurityIdentifier])){if($rule.AccessControlType -eq [Security.AccessControl.AccessControlType]::Allow -and $rule.IdentityReference.Value -notin @($sid,'S-1-5-32-544','S-1-5-18') -and ($rule.FileSystemRights -band $write)){$foreignWrite++}}
                            @{rootAclProtected=[bool]$acl.AreAccessRulesProtected;foreignWriteRuleCount=$foreignWrite;ancestorReparseCount=$reparse}
                        } @() 10 } $session
                        $answer.observed=@{rootAclProtected=[bool]$diagnostic.rootAclProtected;foreignWriteRuleCount=[int]$diagnostic.foreignWriteRuleCount;ancestorReparseCount=[int]$diagnostic.ancestorReparseCount}
                        $answer.status='OBSERVED';$answer.reason='Read-only metadata inspection; no staging or ACL changes.'
                    }
                    'Preflight' {
                        $observation = Guest {
                            $packages = @(Get-AppxPackage | Where-Object Name -like 'Skillhold*')
                            $processes = @(Get-Process -Name 'Skillhold*' -ErrorAction SilentlyContinue)
                            $config = Join-Path $env:LOCALAPPDATA 'Skillhold/config/device.json'
                            $roots = @('.agents/skills','.codex/skills','.claude/skills') | ForEach-Object { Join-Path $env:USERPROFILE $_ }
                            @{ productPackageCount=$packages.Count; productProcessCount=$processes.Count; defaultEnrollmentPresent=(Test-Path -LiteralPath $config); personalSkillRootCount=@($roots | Where-Object { Test-Path -LiteralPath $_ }).Count }
                        }
                        $answer.observed = @{productPackageCount=[int]$observation.productPackageCount;productProcessCount=[int]$observation.productProcessCount;defaultEnrollmentPresent=[bool]$observation.defaultEnrollmentPresent;personalSkillRootCount=[int]$observation.personalSkillRootCount}
                        $answer.status = $(if ($observation.productPackageCount -eq 0 -and $observation.productProcessCount -eq 0 -and -not $observation.defaultEnrollmentPresent -and $observation.personalSkillRootCount -eq 0) {'PASS'} else {'NEEDS_HUMAN'})
                        $answer.reason='Current guest absence inventory; desktop unlock is checked separately by the native child.'
                        if ($command.manifestPath) {
                            $server = Read-PairingServer $command.manifestPath
                            $probe = Guest { param($url) try { $r=Invoke-WebRequest -Uri ($url+'/api/bootstrap') -UseBasicParsing -TimeoutSec 5; @{statusCode=[int]$r.StatusCode;isDevelopment=[bool](($r.Content | ConvertFrom-Json).isDevelopment)} } catch { @{statusCode=0;isDevelopment=$false} } } @([string]$server.url) 10
                            $answer.serverProbe=@{statusCode=[int]$probe.statusCode;isDevelopment=[bool]$probe.isDevelopment}
                            if ($probe.statusCode -ne 200) { $answer.status='NEEDS_HUMAN';$answer.reason='Guest cannot reach the disposable Development bootstrap. No firewall or trust change attempted.' }
                        }
                    }
                    'Install' {
                        if ($null -ne $active) { throw 'Active case.' }
                        if ((Get-FileHash -LiteralPath $packagePath).Hash -cne $expectedPackageHash) { throw 'Package hash.' }
                        $cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new($certificatePath)
                        $signature = Get-AuthenticodeSignature -LiteralPath $packagePath
                        if ($signature.SignerCertificate.Thumbprint -cne $cert.Thumbprint -or $cert.NotAfter.ToUniversalTime() -le [DateTime]::UtcNow) { throw 'Package public signer/expiry.' }
                        Guest {
                            if (@(Get-AppxPackage | Where-Object Name -like 'Skillhold*').Count -or @(Get-Process -Name 'Skillhold*' -ErrorAction SilentlyContinue).Count -or (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Skillhold/config/device.json'))) { throw 'Refuse existing product.' }
                            $base='C:\SkillholdAcceptance\pairing'
                            if (Test-Path -LiteralPath $base) { throw 'Refuse existing pairing staging.' }
                            Assert-GuestPairingAncestors ($base+'\fixtures')
                            $null=New-Item -ItemType Directory -Path ($base+'\fixtures')
                            $acl=New-Object Security.AccessControl.DirectorySecurity
                            $acl.SetAccessRuleProtection($true,$false)
                            foreach($sid in @([Security.Principal.WindowsIdentity]::GetCurrent().User.Value,'S-1-5-32-544','S-1-5-18')){
                                $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
                            }
                            Set-Acl -LiteralPath $base -AclObject $acl
                        }
                        Copy-Item -LiteralPath $packagePath -Destination 'C:\SkillholdAcceptance\pairing\fixtures\product.msix' -ToSession $session
                        Copy-Item -LiteralPath $certificatePath -Destination 'C:\SkillholdAcceptance\pairing\fixtures\public.cer' -ToSession $session
                        Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'guest/pairing-native.ps1') -Destination 'C:\SkillholdAcceptance\pairing\fixtures\pairing-native.ps1' -ToSession $session
                        $runnerHash=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'guest/pairing-native.ps1')).Hash
                        $installed = Guest {
                            param($hash,$thumbprint,$runnerHash)
                            $base='C:\SkillholdAcceptance\pairing\fixtures'
                            Assert-GuestPairingAncestors ($base+'\product.msix')
                            Assert-GuestPairingAncestors ($base+'\public.cer')
                            Assert-GuestPairingAncestors ($base+'\pairing-native.ps1')
                            if ((Get-FileHash -LiteralPath ($base+'\product.msix')).Hash -cne $hash) { throw 'Transferred package hash.' }
                            if ((Get-FileHash -LiteralPath ($base+'\pairing-native.ps1')).Hash -cne $runnerHash) { throw 'Transferred runner hash.' }
                            $cert=[Security.Cryptography.X509Certificates.X509Certificate2]::new($base+'\public.cer')
                            if ($cert.Thumbprint -cne $thumbprint) { throw 'Transferred certificate.' }
                            # Public leaf trust is confined to this disposable guest. Host trust is untouched.
                            $null=Import-Certificate -FilePath ($base+'\public.cer') -CertStoreLocation Cert:\LocalMachine\TrustedPeople
                            Add-AppxPackage -Path ($base+'\product.msix')
                            $p=Get-AppxPackage -Name Skillhold.Development
                            if ($null -eq $p -or $p.Version.ToString() -cne '1.7.0.8') { throw 'Installed identity.' }
                            @{packageFullName=$p.PackageFullName;installLocation=$p.InstallLocation;version=$p.Version.ToString();executable=(Join-Path $p.InstallLocation 'Skillhold.Tray.exe');signerThumbprint=$thumbprint;runnerSha256=$runnerHash}
                        } @($expectedPackageHash,$cert.Thumbprint,$runnerHash) 60
                        $answer.installation=@{packageFullName=[string]$installed.packageFullName;version=[string]$installed.version;packageSha256=$expectedPackageHash;sourceRevision='937dd421848d557f91f00a312e823dc4b9b10358';signerThumbprint=[string]$installed.signerThumbprint}
                        Save-PairingJson $installationPath @{packageFullName=[string]$installed.packageFullName;installLocation=[string]$installed.installLocation;version=[string]$installed.version;executable=[string]$installed.executable;signerThumbprint=[string]$installed.signerThumbprint;runnerSha256=[string]$installed.runnerSha256}
                        $answer.status='PASS';$answer.reason='Exact retained Development package installed in disposable guest; no enrollment requested.'
                    }
                    'RecoverInstall' {
                        if($null -ne $active){throw 'Resolve active native case first.'}
                        $installCommands=@(Get-ChildItem -LiteralPath (Join-Path $root 'commands') -Filter '*.json' -File | ForEach-Object{Read-PairingCommand $_.FullName}|Where-Object{$_.action -ceq 'Install'})
                        if($installCommands.Count -ne 1 -or (Get-FileHash -LiteralPath $packagePath).Hash -cne $expectedPackageHash){throw 'Prior install identity.'}
                        $runnerHash=(Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'guest/pairing-native.ps1')).Hash
                        $cert=[Security.Cryptography.X509Certificates.X509Certificate2]::new($certificatePath)
                        $recovered=Guest {
                            param($packageHash,$runnerHash,$publisher,$thumbprint)
                            $base='C:\SkillholdAcceptance\pairing\fixtures'
                            foreach($name in @('product.msix','pairing-native.ps1','public.cer')){Assert-GuestPairingAncestors ($base+'\'+$name)}
                            if((Get-FileHash -LiteralPath ($base+'\product.msix')).Hash -cne $packageHash -or (Get-FileHash -LiteralPath ($base+'\pairing-native.ps1')).Hash -cne $runnerHash){throw 'Recovery fixture hash.'}
                            $package=Get-AppxPackage -Name Skillhold.Development
                            if($null -eq $package){return @{ready=$false}}
                            if($package.Version.ToString() -cne '1.7.0.8' -or $package.Publisher -cne $publisher){throw 'Recovery package identity.'}
                            @{ready=$true;packageFullName=$package.PackageFullName;installLocation=$package.InstallLocation;version=$package.Version.ToString();executable=(Join-Path $package.InstallLocation 'Skillhold.Tray.exe');signerThumbprint=$thumbprint;runnerSha256=$runnerHash}
                        } @($expectedPackageHash,$runnerHash,$cert.Subject,$cert.Thumbprint)
                        if(-not $recovered.ready){$answer.status='RUNNING';$answer.reason='Original deployment has no registered package yet; no repeat install was submitted.';break}
                        $installed=$recovered
                        $record=@{packageFullName=[string]$installed.packageFullName;installLocation=[string]$installed.installLocation;version=[string]$installed.version;executable=[string]$installed.executable;signerThumbprint=[string]$installed.signerThumbprint;runnerSha256=[string]$installed.runnerSha256}
                        if(-not(Test-Path -LiteralPath $installationPath)){Save-PairingJson $installationPath $record}
                        $answer.status='PASS';$answer.reason='Original deployment independently observed and fixture hashes verified; no install repeated.'
                        $answer.installation=@{packageFullName=[string]$installed.packageFullName;version=[string]$installed.version;packageSha256=$expectedPackageHash;sourceRevision='937dd421848d557f91f00a312e823dc4b9b10358'}
                    }
                    'Run' {
                        if ($null -ne $active -or $null -eq $installed) { throw 'Case ownership/installation.' }
                        if (-not $command.case) { throw 'Case required.' }
                        $server=Read-PairingServer $command.manifestPath
                        if ($command.case -eq 'production-http' -and $server.environment -cne 'Production') { throw 'Production fixture required.' }
                        if ($command.case -ne 'production-http' -and $server.environment -cne 'Development') { throw 'Development fixture required.' }
                        if ($command.case -eq 'attempt-timeout' -and $server.pairingMinutes -le 15) { throw 'Longer actual deadline required.' }
                        if ($command.case -eq 'server-expiry' -and $server.pairingMinutes -ne 10) { throw 'Default real deadline required.' }
                        $seconds=$(switch($command.case) {'server-expiry'{680} 'attempt-timeout'{1000} default{100}})
                        $runRoot='C:\SkillholdAcceptance\pairing\'+$command.id
                        $request=@{schemaVersion=1;runId=$command.id;scenario='pairing-negative';case=$command.case;serverUri=[string]$server.url;timeoutSeconds=$seconds;executable=[string]$installed.executable;configRoot=$runRoot+'\config';dataRoot=$runRoot+'\data'}
                        $body=$request | ConvertTo-Json -Compress
                        # Reserve ownership and evidence before a transport can time out after dispatch.
                        $active=@{runId=$command.id;case=$command.case;runRoot=$runRoot;startedUtc=[DateTime]::UtcNow.ToString('o');timeoutSeconds=$seconds;manifestPath=$command.manifestPath}
                        Save-PairingJson (Join-Path $root ('request-'+$command.id+'.json')) @{vmGuid=$vmId.ToString('D');request=$request;runnerSha256=[string]$installed.runnerSha256;packageSha256=$expectedPackageHash;serverManifestSha256=[string]$server.manifestSha256}
                        Save-PairingJson $pendingPath $active
                        Guest {
                            param($runRoot,$body,$sid,$id,$seconds,$runnerHash)
                            Assert-GuestPairingAncestors $runRoot
                            Assert-GuestPairingAncestors 'C:\SkillholdAcceptance\pairing\fixtures\pairing-native.ps1'
                            if((Get-FileHash -LiteralPath 'C:\SkillholdAcceptance\pairing\fixtures\pairing-native.ps1').Hash -cne $runnerHash){throw 'Runner changed.'}
                            if (Test-Path -LiteralPath $runRoot) { throw 'Run already exists.' }
                            $null=New-Item -ItemType Directory -Path $runRoot
                            [IO.File]::WriteAllText(($runRoot+'\request.json'),$body)
                            $name='SkillholdPairing-'+$id
                            $arguments='-NoProfile -NonInteractive -Mta -ExecutionPolicy RemoteSigned -File "C:\SkillholdAcceptance\pairing\fixtures\pairing-native.ps1" -RequestPath "'+$runRoot+'\request.json" -OutputPath "'+$runRoot+'\result.json"'
                            $action=New-ScheduledTaskAction -Execute ($env:SystemRoot+'\System32\WindowsPowerShell\v1.0\powershell.exe') -Argument $arguments
                            $principal=New-ScheduledTaskPrincipal -UserId $sid -LogonType Interactive -RunLevel Limited
                            $settings=New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::FromSeconds($seconds+60)) -MultipleInstances IgnoreNew
                            $null=Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings
                            Start-ScheduledTask -TaskName $name
                        } @($runRoot,$body,$guestSid,$command.id,$seconds,[string]$installed.runnerSha256)
                        $answer.runId=$active.runId;$answer.status='RUNNING';$answer.reason='One Interactive native case dispatched; collect this run without resubmitting.'
                    }
                    'Collect' {
                        if ($null -eq $active) { throw 'No active case.' }
                        $data=Guest {
                            param($runRoot,$id)
                            $path=$runRoot+'\result.json'
                            Assert-GuestPairingAncestors $path
                            $task=Get-ScheduledTask -TaskName ('SkillholdPairing-'+$id) -ErrorAction SilentlyContinue
                            $taskState=$(if($task){$task.State.ToString()}else{'Absent'})
                            if (-not (Test-Path -LiteralPath $path) -or $taskState -eq 'Running') { return @{ready=$false;taskState=$taskState} }
                            $file=Get-Item -LiteralPath $path -Force
                            if ($file.Length -gt 65536 -or ($file.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Invalid result file.' }
                            @{ready=$true;bytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($path))}
                        } @($active.runRoot,$active.runId)
                        $answer.runId=$active.runId
                        if (-not $data.ready) { $answer.status='RUNNING';$answer.reason='Same run pending; no resubmission.';$answer.taskState=[string]$data.taskState;break }
                        $bytes=[Convert]::FromBase64String([string]$data.bytes)
                        $result=[Text.Encoding]::UTF8.GetString($bytes) | ConvertFrom-Json
                        Assert-PairingResult $result $active
                        $guestResultPath=Join-Path $root ('result-'+$active.runId+'.json')
                        Save-PairingBytes $guestResultPath $bytes
                        $hashBytes=[Text.Encoding]::UTF8.GetBytes(([ordered]@{resultSha256=(Get-FileHash -LiteralPath $guestResultPath).Hash;requestSha256=(Get-FileHash -LiteralPath (Join-Path $root ('request-'+$active.runId+'.json'))).Hash}|ConvertTo-Json))
                        Save-PairingBytes (Join-Path $root ('hashes-'+$active.runId+'.json')) $hashBytes
                        Guest {param($id) $task=Get-ScheduledTask -TaskName ('SkillholdPairing-'+$id);if($task.State.ToString() -ne 'Running'){Unregister-ScheduledTask -TaskName $task.TaskName -Confirm:$false}} @($active.runId)
                        $answer.status=$result.status;$answer.reason='Immutable native result collected.';$answer.resultPath=$guestResultPath
                        # A retained tray makes another run unsafe. Preserve ownership instead of overlapping.
                        if ($result.PSObject.Properties['cleanupComplete'] -and $result.cleanupComplete -eq $true) { Remove-Item -LiteralPath $pendingPath;$active=$null }
                    }
                    'Diagnose' {
                        if($null -eq $active -or $null -eq $installed){throw 'Pending native context required.'}
                        $marker=Join-Path $root ('diagnostic-request-'+$active.runId+'.json')
                        if(Test-Path -LiteralPath $marker){$answer.status='RUNNING';$answer.reason='Original diagnostic already dispatched; collect it without repeating.';break}
                        $nativePath=Join-Path $root ('result-'+$active.runId+'.json')
                        Assert-PairingPath $nativePath
                        $native=[IO.File]::ReadAllText($nativePath)|ConvertFrom-Json
                        Assert-PairingResult $native $active
                        $inspector=Join-Path $PSScriptRoot 'guest/pairing-inspect.ps1'
                        $hash=(Get-FileHash -LiteralPath $inspector).Hash
                        Copy-Item -LiteralPath $inspector -Destination 'C:\SkillholdAcceptance\pairing\fixtures\pairing-inspect.ps1' -ToSession $session
                        Save-PairingJson $marker @{runId=$active.runId;trayPid=[int]$native.observations.trayPid;scriptSha256=$hash;dispatchedUtc=[DateTime]::UtcNow.ToString('o')}
                        Guest {
                            param($runRoot,$id,$sid,$trayPid,$hash)
                            $script='C:\SkillholdAcceptance\pairing\fixtures\pairing-inspect.ps1'
                            Assert-GuestPairingAncestors $script
                            Assert-GuestPairingAncestors ($runRoot+'\diagnostic.json')
                            if((Get-FileHash -LiteralPath $script).Hash -cne $hash){throw 'Inspector hash.'}
                            $name='SkillholdPairingInspect-'+$id
                            if(Get-ScheduledTask -TaskName $name -ErrorAction SilentlyContinue){throw 'Inspector already registered.'}
                            $arguments='-NoProfile -NonInteractive -Mta -ExecutionPolicy RemoteSigned -File "'+$script+'" -RequestPath "'+$runRoot+'\request.json" -OutputPath "'+$runRoot+'\diagnostic.json" -TrayProcessId '+$trayPid
                            $action=New-ScheduledTaskAction -Execute ($env:SystemRoot+'\System32\WindowsPowerShell\v1.0\powershell.exe') -Argument $arguments
                            $principal=New-ScheduledTaskPrincipal -UserId $sid -LogonType Interactive -RunLevel Limited
                            $settings=New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::FromSeconds(120)) -MultipleInstances IgnoreNew
                            $null=Register-ScheduledTask -TaskName $name -Action $action -Principal $principal -Settings $settings
                            Start-ScheduledTask -TaskName $name
                        } @($active.runRoot,$active.runId,$guestSid,[int]$native.observations.trayPid,$hash) 60
                        $answer.status='RUNNING';$answer.reason='Owned-process redacted diagnostic dispatched; no pairing invoked.';$answer.runId=$active.runId
                    }
                    'CollectDiagnostic' {
                        if($null -eq $active){throw 'Pending run required.'}
                        $data=Guest {
                            param($runRoot,$id)
                            $path=$runRoot+'\diagnostic.json'
                            Assert-GuestPairingAncestors $path
                            $task=Get-ScheduledTask -TaskName ('SkillholdPairingInspect-'+$id) -ErrorAction SilentlyContinue
                            $state=$(if($task){$task.State.ToString()}else{'Absent'})
                            if(-not(Test-Path -LiteralPath $path) -or $state -eq 'Running'){return @{ready=$false;taskState=$state}}
                            if((Get-Item -LiteralPath $path).Length -gt 65536){throw 'Diagnostic size.'}
                            @{ready=$true;bytes=[Convert]::ToBase64String([IO.File]::ReadAllBytes($path))}
                        } @($active.runRoot,$active.runId)
                        $answer.runId=$active.runId
                        if(-not $data.ready){$answer.status='RUNNING';$answer.reason='Same diagnostic pending; no repeat dispatch.';$answer.taskState=[string]$data.taskState;break}
                        $bytes=[Convert]::FromBase64String([string]$data.bytes)
                        $report=[Text.Encoding]::UTF8.GetString($bytes)|ConvertFrom-Json
                        Assert-PairingDiagnostic $report $active
                        $path=Join-Path $root ('diagnostic-'+$active.runId+'.json')
                        Save-PairingBytes $path $bytes
                        $hashes=[ordered]@{diagnosticSha256=(Get-FileHash -LiteralPath $path).Hash;nativeResultSha256=(Get-FileHash -LiteralPath (Join-Path $root ('result-'+$active.runId+'.json'))).Hash;diagnosticRequestSha256=(Get-FileHash -LiteralPath (Join-Path $root ('diagnostic-request-'+$active.runId+'.json'))).Hash}
                        Save-PairingBytes (Join-Path $root ('diagnostic-hashes-'+$active.runId+'.json')) ([Text.Encoding]::UTF8.GetBytes(($hashes|ConvertTo-Json)))
                        $answer.status=$report.status;$answer.reason='Separate immutable redacted diagnostic collected; original native verdict preserved.';$answer.diagnosticPath=$path
                        if($report.cleanupComplete){
                            $inventory=Guest {
                                param($configRoot,$packageRoot)
                                Assert-GuestPairingAncestors $configRoot
                                $all=@(Get-CimInstance Win32_Process -Filter "Name='Skillhold.Tray.exe' OR Name='Skillhold.Agent.exe'" -ErrorAction Stop)
                                foreach($process in $all){if(-not $process.ExecutablePath){throw 'Process inventory unavailable.'}}
                                $scoped=@($all|Where-Object{$_.ExecutablePath.StartsWith($packageRoot+'\',[StringComparison]::OrdinalIgnoreCase)})
                                $enrolled=Test-Path -LiteralPath ($configRoot+'\device.json') -ErrorAction Stop
                                @{productProcessCount=$scoped.Count;enrollmentPresent=[bool]$enrolled}
                            } @($active.runRoot+'\config',[string]$installed.installLocation)
                            if($inventory.productProcessCount -ne 0 -or $inventory.enrollmentPresent){throw 'Independent cleanup inventory disagrees.'}
                            Save-PairingJson (Join-Path $root ('resolution-'+$active.runId+'.json')) @{schemaVersion=1;status='PASS';scope='cleanup-only';runId=$active.runId;collectedUtc=[DateTime]::UtcNow.ToString('o');productProcessCount=[int]$inventory.productProcessCount;enrollmentPresent=[bool]$inventory.enrollmentPresent;originalNativeVerdict='UNVERIFIED'}
                            Guest {param($id) Unregister-ScheduledTask -TaskName ('SkillholdPairingInspect-'+$id) -Confirm:$false} @($active.runId)
                            Remove-Item -LiteralPath $pendingPath
                            $active=$null
                        }
                    }
                    'Stop' {
                        if ($null -ne $active) { throw 'Collect and resolve active case before closing transport.' }
                        $stop=$true;$answer.status='PASS';$answer.reason='Operator transport closing; package and evidence preserved.'
                    }
                    'Restart' {
                        $stop=$true;$answer.status='PASS';$answer.reason='Operator transport returning for reviewed recovery; pending run ownership remains on disk.'
                    }
                }
            } catch {
                $answer.status='UNVERIFIED';$answer.reason='Fixed operator action failed; inspect the stated stage without credentials or raw exceptions.'
                $answer.failureCategory=$_.CategoryInfo.Category.ToString();$answer.failureLine=$_.InvocationInfo.ScriptLineNumber
                if($_.Exception.Message -match '^Bounded guest failure: ([-a-z]+); line ([0-9]+); category ([a-zA-Z]+)$'){$answer.guestFailureCode=$Matches[1];$answer.guestFailureLine=[int]$Matches[2];$answer.guestFailureCategory=$Matches[3]}
            }
            Save-PairingJson $responsePath $answer
        }
        if (-not $stop) { Start-Sleep -Seconds 2 }
    }
} catch {
    if (Test-Path -LiteralPath $root) {
        $code='operator-prerequisite-failed'
        foreach($entry in @(@('Guest staging ACL principal.','staging-writable-by-other-principal'),@('Guest staging ACL.','staging-acl-inherited'),@('Guest staging owner.','staging-owner-mismatch'),@('Guest reparse ancestor.','staging-reparse-point'),@('Guest identity/interactive user.','interactive-user-unavailable'))){if($_.Exception.Message.Contains($entry[0])){$code=$entry[1];break}}
        Save-PairingJson (Join-Path $root ('operator-error-'+[guid]::NewGuid().ToString('D')+'.json')) @{schemaVersion=1;status='NEEDS_HUMAN';stage=$step;failureCode=$code;reason='Host elevation, VM readiness, private guest authentication or interactive guest identity could not be established.';category=$_.CategoryInfo.Category.ToString();line=$_.InvocationInfo.ScriptLineNumber}
    }
} finally {
    $GuestCredential=$null
    if ($null -ne $session -and $session.Availability.ToString() -eq 'Available') { Remove-PSSession $session }
    if ($owned) { $owner.ReleaseMutex() }
    if ($null -ne $owner) { $owner.Dispose() }
}
