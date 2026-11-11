param([Parameter(Mandatory=$true)][string]$RequestPath, [Parameter(Mandatory=$true)][string]$OutputPath)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Assert-PairingPath([string]$Path) {
    if ($Path -notmatch '^[Cc]:\\' -or $Path.Contains('/') -or $Path.Contains('"') -or $Path.Contains('..') -or $Path.Substring(2).Contains(':')) { throw 'Path refused.' }
    $full = [IO.Path]::GetFullPath($Path).TrimEnd('\')
    $cursor = $full
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            if ((Get-Item -LiteralPath $cursor -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Reparse path refused.' }
        }
        $next = Split-Path -Parent $cursor
        if ($next -eq $cursor) { break }; $cursor = $next
    }
    return $full
}
function Read-PairingRequest([string]$Path, [string]$Destination) {
    $file = Get-Item -LiteralPath (Assert-PairingPath $Path)
    if ($file.Length -gt 16384 -or $file.Length -eq 0) { throw 'Request size refused.' }
    $json = [IO.File]::ReadAllText($file.FullName)
    # Exact field occurrence counts also reject duplicate keys before ConvertFrom-Json collapses them.
    if ([regex]::Matches($json, '"(?:[^"\\]|\\.)*"\s*:').Count -ne 9) { throw 'Fields refused.' }
    $r = $json | ConvertFrom-Json
    $fields = @('schemaVersion','runId','scenario','case','serverUri','timeoutSeconds','executable','configRoot','dataRoot')
    if (@($r.PSObject.Properties).Count -ne $fields.Count) { throw 'Fields refused.' }
    foreach ($field in $fields) { if ([regex]::Matches($json, ('"'+$field+'"\s*:')).Count -ne 1 -or $null -eq $r.PSObject.Properties[$field]) { throw 'Fields refused.' } }
    if ($r.schemaVersion -isnot [int] -or $r.schemaVersion -ne 1 -or $r.scenario -cne 'pairing-negative') { throw 'Schema refused.' }
    if ($r.runId -isnot [string] -or $r.runId -cnotmatch '^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$') { throw 'Run refused.' }
    $limits = @{'http-unchecked'=120; 'production-http'=120; 'cancel-pending'=180; 'server-expiry'=1050; 'attempt-timeout'=1050}
    if ($r.case -isnot [string] -or -not $limits.ContainsKey($r.case)) { throw 'Case refused.' }
    if ($r.timeoutSeconds -isnot [int] -or $r.timeoutSeconds -lt 30 -or $r.timeoutSeconds -gt $limits[$r.case] -or ($r.case -eq 'attempt-timeout' -and $r.timeoutSeconds -lt 930)) { throw 'Deadline refused.' }
    $uri = $null; $ip = $null
    if ($r.serverUri -isnot [string] -or -not [Uri]::TryCreate($r.serverUri,[UriKind]::Absolute,[ref]$uri) -or $uri.Scheme -cne 'http' -or $uri.UserInfo -or $uri.Query -or $uri.Fragment -or $uri.AbsolutePath -cne '/' -or -not [Net.IPAddress]::TryParse($uri.DnsSafeHost,[ref]$ip)) { throw 'Server refused.' }
    $root = 'C:\SkillholdAcceptance\pairing\' + $r.runId
    if ((Assert-PairingPath $r.configRoot) -ine ($root+'\config') -or (Assert-PairingPath $r.dataRoot) -ine ($root+'\data')) { throw 'Roots refused.' }
    if ((Assert-PairingPath $Destination) -ine ($root+'\result.json') -or -not (Test-Path -LiteralPath $root -PathType Container)) { throw 'Output refused.' }
    if (Test-Path -LiteralPath $Destination) { throw 'Existing result refused.' }
    $exe = Assert-PairingPath $r.executable
    if ([IO.Path]::GetFileName($exe) -cne 'Skillhold.Tray.exe' -or -not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Executable refused.' }
    return $r
}
function Get-PairingState([string]$Text) {
    if ($Text -ceq 'Enter an HTTPS server address without a path. HTTP requires the Development checkbox.') { return 'local-http-refused' }
    if ($Text -cmatch '^Approval code: [^\r\n]+\r?\nSign in to the dashboard and approve this computer\. You can approve on another device\. Waiting for approval\u2026$') { return 'approval-waiting' }
    if ($Text -ceq 'Pairing cancelled or timed out. Select Pair this computer to try again.') { return 'cancelled-or-timeout' }
    if ($Text -ceq 'Pairing expired. Start again to request a new code.') { return 'ui-expired' }
    if ($Text -ceq 'HTTP is allowed only for a server running in Development mode.') { return 'development-bootstrap-refused' }
    if ($Text -ceq 'The server rejected the request.') { return 'api-error-visible' }
    if ([string]::IsNullOrEmpty($Text)) { return 'empty' }
    return 'unrecognized'
}
function Get-StartupGuidance([string]$Text) {
    switch -CaseSensitive ($Text) {
        'Start at sign-in is enabled.' { return 'enabled' }
        'Start background sync automatically when you sign in. Pairing starts sync for this session either way.' { return 'choice-available' }
        'Start at sign-in is disabled. Enable Skillhold in Windows Settings > Apps > Startup.' { return 'windows-settings' }
        'Start at sign-in is disabled by your administrator. Contact your administrator to change it.' { return 'disabled-policy' }
        'Start at sign-in is enabled by your administrator. Contact your administrator to change it.' { return 'enabled-policy' }
        'Windows startup settings could not be read. You can still pair; your choice will be checked again after approval.' { return 'read-failed' }
        default { return 'unrecognized' }
    }
}
function Test-PairingCleanup([bool]$QuitInvoked,[bool]$TrayPresent,[int]$AgentCount,[int]$EnrollmentCount,[bool]$InventoryComplete) {
    return $QuitInvoked -and -not $TrayPresent -and $InventoryComplete -and $AgentCount -eq 0 -and $EnrollmentCount -eq 0
}
function Get-PairingEnrollmentCount([string]$ConfigRoot) {
    $null=Assert-PairingPath $ConfigRoot
    if(-not(Test-Path -LiteralPath $ConfigRoot -ErrorAction Stop)){return 0}
    if(-not(Test-Path -LiteralPath $ConfigRoot -PathType Container -ErrorAction Stop)){throw 'Configuration directory unavailable.'}
    return @(Get-ChildItem -LiteralPath $ConfigRoot -Filter device.json -File -ErrorAction Stop).Count
}
# The host must hash-match this staged script before its Interactive task launch.
# Tests extract the pure helpers above through the parser, never run this entry point.
$r = Read-PairingRequest $RequestPath $OutputPath
$result = @{schemaVersion=1;runId=$r.runId;scenario=$r.scenario;case=$r.case;status='UNVERIFIED';reason='incomplete';startedUtc=[DateTime]::UtcNow.ToString('o');completedUtc=$null;transitions=@();startup=@{checked=$false;enabled=$false;guidance='unrecognized'};observations=@{trayPid=0;agentCount=0;enrollmentCount=0;sessionId=0};cleanupComplete=$false;limits=@('ui-only-server-enforcement-unverified','fresh-challenge-unverified','installed-package-source-unverified')}
$mutex=$null; $held=$false; $ownerId=0; $window=$null; $watchdog=$null; $packageRoot=$null; $quitInvoked=$false
# Reserve twelve seconds for bounded graceful cleanup inside the total budget.
$deadline=[DateTime]::UtcNow.AddSeconds($r.timeoutSeconds-12)
function Add-Transition([string]$State) { $result.transitions += @{state=$State;utc=[DateTime]::UtcNow.ToString('o')} }
try {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PairingDesktop {
 [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint f,bool i,uint a);
 [DllImport("user32.dll")] static extern bool SwitchDesktop(IntPtr d);
 [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c,string t);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
 public static bool Unlocked(){var d=OpenInputDesktop(0,false,0x100);if(d==IntPtr.Zero)return false;try{return SwitchDesktop(d);}finally{CloseDesktop(d);}}
 public static System.Threading.Timer Watch(int ms){return new System.Threading.Timer(s=>Environment.Exit(2),null,ms,System.Threading.Timeout.Infinite);}
}
'@
    $watchdog=[PairingDesktop]::Watch($r.timeoutSeconds*1000)
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $self=[Diagnostics.Process]::GetCurrentProcess()
    $result.observations.sessionId=$self.SessionId
    $computer=Get-CimInstance Win32_ComputerSystem
    if ($computer.Model -ne 'Virtual Machine' -or $computer.Manufacturer -ne 'Microsoft Corporation' -or $env:USERNAME -cne 'agent') { throw 'Guest required.' }
    $sessionUser=Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" | Where-Object { $_.SessionId -eq $self.SessionId } | ForEach-Object { Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid }
    if ($self.SessionId -eq 0 -or -not [Environment]::UserInteractive -or -not @($sessionUser | Where-Object {$_.Sid -eq $identity.User.Value}).Count -or -not [PairingDesktop]::Unlocked()) { $result.status='NEEDS_HUMAN'; $result.reason='matching-unlocked-interactive-session-required'; throw 'Gate.' }
    if ([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'MTA') { throw 'MTA required.' }
    $mutex=[Threading.Mutex]::new($false,('Global\SkillholdAcceptance-Action-'+$identity.User.Value))
    try { $held=$mutex.WaitOne(0) } catch [Threading.AbandonedMutexException] { $held=$true }
    if (-not $held) { throw 'Desktop busy.' }
    $packages=@(Get-AppxPackage -Name Skillhold.Development)
    if ($packages.Count -ne 1) { throw 'Package required.' }
    $packageRoot=(Assert-PairingPath $packages[0].InstallLocation)+'\'
    # Package identity is established live; no current-head source claim.
    if (-not $r.executable.StartsWith($packageRoot,[StringComparison]::OrdinalIgnoreCase)) { throw 'Package path mismatch.' }
    if (Test-Path -LiteralPath (Join-Path $r.configRoot 'device.json')) { throw 'Existing enrollment refused.' }
    # A preexisting owner could select a different run's context. Do not activate it.
    if (@(Get-CimInstance Win32_Process -Filter "Name='Skillhold.Tray.exe' OR Name='Skillhold.Agent.exe'" | Where-Object {$_.ExecutablePath -and $_.ExecutablePath.StartsWith($packageRoot,[StringComparison]::OrdinalIgnoreCase)}).Count) { throw 'Existing package process refused.' }
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    function Assert-Desktop {
        if ([DateTime]::UtcNow -ge $deadline) { throw [TimeoutException]::new() }
        if (-not [PairingDesktop]::Unlocked()) {$result.status='NEEDS_HUMAN';$result.reason='desktop-locked';throw 'Gate.'}
    }
    function Control($Root,[string]$Id) {
        $e=$Root.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::AutomationIdProperty,$Id))
        if ($null -eq $e -or $e.Current.ProcessId -ne $ownerId -or $Root.Current.ProcessId -ne $ownerId) { throw 'Owned control absent.' }; return $e
    }
    function Invoke-Control($Root,[string]$Id) { Assert-Desktop; (Control $Root $Id).GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    function Find-Pairing {
        $until=[DateTime]::UtcNow.AddSeconds(12)
        do {
            Assert-Desktop
            $roots=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$ownerId))
            foreach($root in $roots) { [uint32]$rootPid=0; if ($root.Current.NativeWindowHandle -ne 0 -and -not $root.Current.IsOffscreen -and [PairingDesktop]::GetWindowThreadProcessId([IntPtr]::new($root.Current.NativeWindowHandle),[ref]$rootPid) -ne 0 -and $rootPid -eq $ownerId) { try { $null=Control $root 'Server';$null=Control $root 'Cancel';return $root } catch {} } }
            Start-Sleep -Milliseconds 200
        } while([DateTime]::UtcNow -lt $until)
        throw 'Pairing window unavailable.'
    }
    function Launch-Tray { Start-Process -FilePath $r.executable -ArgumentList @('--config-root',('"'+$r.configRoot+'"'),'--data-root',('"'+$r.dataRoot+'"')) -PassThru }
    $process=Launch-Tray; $ownerId=$process.Id; $result.observations.trayPid=$ownerId
    $process.Refresh()
    if($process.HasExited -or $process.SessionId -ne $self.SessionId -or $process.MainModule.FileName -ine $r.executable){throw 'Launch identity mismatch.'}
    $ownerStart=$process.StartTime.ToUniversalTime()
    $window=Find-Pairing
    Add-Transition 'owned-pairing-window'
    $ready=[DateTime]::UtcNow.AddSeconds(10)
    while (-not (Control $window 'Pair').Current.IsEnabled) { Assert-Desktop; if([DateTime]::UtcNow -gt $ready){throw 'Pair unavailable.'};Start-Sleep -Milliseconds 200 }
    $startup=Control $window 'Startup'
    $result.startup=@{enabled=$startup.Current.IsEnabled;checked=($startup.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState.ToString() -eq 'On');guidance=(Get-StartupGuidance (Control $window 'StartupGuidance').Current.Name)}
    (Control $window 'Server').GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue($r.serverUri)
    $toggle=(Control $window 'Http').GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
    if (($toggle.Current.ToggleState.ToString() -eq 'On') -ne ($r.case -ne 'http-unchecked')) { $toggle.Toggle() }
    Invoke-Control $window 'Pair'; $attemptAt=[DateTime]::UtcNow; Add-Transition 'pair-invoked'
    $last=''; $pending=$false; $firstPending=$null
    do {
        Assert-Desktop
        $internalText=(Control $window 'Status').Current.Name
        $state=Get-PairingState $internalText
        if($state -ne $last){Add-Transition $state;$last=$state}
        if($state -eq 'approval-waiting'){$pending=$true;$firstPending=$internalText}
        if($r.case -eq 'http-unchecked' -and $state -eq 'local-http-refused'){$result.status='PASS';$result.reason='local-http-refusal-observed';break}
        if($r.case -eq 'production-http' -and $state -notin @('empty','unrecognized')){$result.reason='api-400-https-required-needs-independent-evidence';break}
        if($r.case -eq 'cancel-pending' -and $pending){
            Invoke-Control $window 'Cancel'; Add-Transition 'cancel-invoked'
            $settle=[DateTime]::UtcNow.AddSeconds(10)
            while((Get-PairingState (Control $window 'Status').Current.Name) -ne 'cancelled-or-timeout'){Assert-Desktop;if([DateTime]::UtcNow -gt $settle){throw 'Cancel did not settle.'};Start-Sleep -Milliseconds 200}
            Add-Transition 'cancelled-or-timeout'
            $secondary=Launch-Tray;$null=$secondary.Id
            $window=Find-Pairing
            if($window.Current.ProcessId -ne $ownerId -or $window.Current.IsOffscreen){throw 'Owner did not reopen.'}
            Add-Transition 'same-owner-reopened'
            Invoke-Control $window 'Pair'
            $retry=[DateTime]::UtcNow.AddSeconds(15)
            while((Get-PairingState (Control $window 'Status').Current.Name) -ne 'approval-waiting'){Assert-Desktop;if([DateTime]::UtcNow -gt $retry){throw 'Retry unavailable.'};Start-Sleep -Milliseconds 200}
            if((Control $window 'Status').Current.Name -ceq $firstPending){throw 'Fresh wait not established.'}
            Add-Transition 'retry-approval-waiting';Invoke-Control $window 'Cancel'
            $settle=[DateTime]::UtcNow.AddSeconds(10)
            while((Get-PairingState (Control $window 'Status').Current.Name) -ne 'cancelled-or-timeout'){Assert-Desktop;if([DateTime]::UtcNow -gt $settle){throw 'Retry cancel did not settle.'};Start-Sleep -Milliseconds 200}
            Add-Transition 'retry-cancelled'
            $result.reason='retry-wait-observed-fresh-challenge-not-independently-proved';break
        }
        if($r.case -eq 'server-expiry' -and $state -eq 'ui-expired'){$result.reason='ui-expiry-observed-server-enforcement-unverified';break}
        if($r.case -eq 'attempt-timeout' -and $state -eq 'cancelled-or-timeout'){
            if(([DateTime]::UtcNow-$attemptAt).TotalSeconds -lt 900){$result.status='FAIL';$result.reason='attempt-ended-before-fifteen-minutes'}else{$result.status='PASS';$result.reason='fifteen-minute-ui-timeout-observed'};break
        }
        Start-Sleep -Milliseconds 300
    }while($true)
} catch {
    if ($result.reason -eq 'incomplete') { $result.reason='native-operation-incomplete' }
    if ($_.Exception -is [TimeoutException]) { $result.status='FAIL';$result.reason='total-deadline-exceeded' }
} finally {
    if($ownerId -gt 0){
        try {
            if([PairingDesktop]::Unlocked() -and (Get-Process -Id $ownerId).StartTime.ToUniversalTime() -eq $ownerStart -and (Get-Process -Id $ownerId).MainModule.FileName -ieq $r.executable){
                if($null -ne $window){try {(Control $window 'Cancel').GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()}catch{}}
                $callback=[PairingDesktop]::FindWindow(('Skillhold.Tray.'+$ownerId),'Skillhold tray callback')
                [uint32]$nativeOwner=0
                if($callback -ne [IntPtr]::Zero -and [PairingDesktop]::GetWindowThreadProcessId($callback,[ref]$nativeOwner) -ne 0 -and $nativeOwner -eq $ownerId){
                    $null=[PairingDesktop]::PostMessage($callback,0x8001,[IntPtr]::new(-1),[IntPtr]::new(0x007B))
                    $until=[DateTime]::UtcNow.AddSeconds(3);$quit=$null
                    do{
                        $menus=[System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$ownerId))
                        foreach($menu in $menus){$q=$menu.FindFirst([System.Windows.Automation.TreeScope]::Descendants,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::NameProperty,'Quit tray'));if($null -ne $q -and $q.Current.ProcessId -eq $ownerId -and $q.Current.ControlType -eq [System.Windows.Automation.ControlType]::MenuItem){$quit=$q;break}}
                        if($null -ne $quit){$quit.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke();$quitInvoked=$true;break};Start-Sleep -Milliseconds 100
                    }while([DateTime]::UtcNow -lt $until)
                    $p=Get-Process -Id $ownerId -ErrorAction SilentlyContinue
                    if($null -ne $p){$null=$p.WaitForExit(5000)}
                }
            }
        }catch{}
        if(Get-Process -Id $ownerId -ErrorAction SilentlyContinue){$result.status='UNVERIFIED';$result.reason='owner-remains-operator-cleanup-required'}else{$result.cleanupComplete=$quitInvoked}
    }
    $inventoryComplete=$false
    try {
        $result.observations.enrollmentCount=Get-PairingEnrollmentCount $r.configRoot
        if($result.observations.enrollmentCount -gt 0){$result.status='FAIL';$result.reason='unexpected-enrollment-file'}
        if($null -ne $packageRoot){$agentIds=@(Get-CimInstance Win32_Process -Filter "Name='Skillhold.Agent.exe'" | Where-Object {$_.ExecutablePath -and $_.ExecutablePath.StartsWith($packageRoot,[StringComparison]::OrdinalIgnoreCase) -and $_.CommandLine -and $_.CommandLine.Contains($r.configRoot)} | ForEach-Object {[int]$_.ProcessId});$result.observations.agentCount=$agentIds.Count;if($agentIds.Count){$result.status='FAIL';$result.reason='unexpected-scoped-agent'};$inventoryComplete=$true}
    }catch{$result.status='UNVERIFIED';$result.reason='final-inventory-incomplete'}
    $trayPresent=$ownerId -gt 0 -and $null -ne (Get-Process -Id $ownerId -ErrorAction SilentlyContinue)
    $result.cleanupComplete=Test-PairingCleanup $quitInvoked $trayPresent $result.observations.agentCount $result.observations.enrollmentCount $inventoryComplete
    $result.completedUtc=[DateTime]::UtcNow.ToString('o')
    $temp=$OutputPath+'.tmp'
    try { if(Test-Path -LiteralPath $temp){throw 'Existing temporary result.'};[IO.File]::WriteAllText($temp,($result|ConvertTo-Json -Depth 8),[Text.UTF8Encoding]::new($false));[IO.File]::Move($temp,$OutputPath) }finally{if($held){$mutex.ReleaseMutex()};if($null -ne $mutex){$mutex.Dispose()};if($null -ne $watchdog){$watchdog.Dispose()}}
}
