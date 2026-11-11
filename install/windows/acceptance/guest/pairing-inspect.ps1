param(
    [Parameter(Mandatory=$true)][string]$RequestPath,
    [Parameter(Mandatory=$true)][string]$OutputPath,
    [Parameter(Mandatory=$true)][ValidateRange(1,2147483647)][int]$TrayProcessId
)
Set-StrictMode -Version Latest
$ErrorActionPreference='Stop'

function Get-InspectLabel([string]$Text) {
    switch -CaseSensitive ($Text) {
        'OK' { 'ok' }
        'Cancel and close' { 'cancel' }
        'Pair this computer' { 'pair' }
        'Open dashboard' { 'open' }
        'Start at sign-in' { 'startup' }
        'Allow HTTP for a Development server' { 'http' }
        'Quit tray' { 'quit' }
        default { 'other' }
    }
}
function Get-InspectId([string]$Id) {
    if($Id -cin @('Server','Http','Pair','Cancel','Status','Startup','StartupGuidance','Open')){return $Id}
    return 'other'
}
function Get-InspectText([string]$Text) {
    if($Text.StartsWith('Skillhold could not start. Saved enrollment was preserved.',[StringComparison]::Ordinal)) {
        return @{kind='startup-failure';hresults=@([regex]::Matches($Text,'(?i)\b0x[0-9a-f]{8}\b') | Select-Object -First 8 | ForEach-Object {$_.Value.ToUpperInvariant().Replace('0X','0x')})}
    }
    if((Get-PairingState $Text) -ceq 'approval-waiting'){return @{kind='approval-waiting';hresults=@()}}
    return @{kind='other';hresults=@()}
}
function Test-InspectCleanup([bool]$Exited,[bool]$Present,[int]$Agents,[int]$Enrollments,[bool]$Complete) {
    return $Exited -and -not $Present -and $Complete -and $Agents -eq 0 -and $Enrollments -eq 0
}
function Test-InspectCommandLine([string]$CommandLine,[string]$ConfigRoot) {
    $escaped=[regex]::Escape($ConfigRoot)
    return $CommandLine -cmatch ('(?:^|\s)--config-root\s+(?:"'+$escaped+'"|'+$escaped+'(?=\s|$))')
}
# Import named definitions only. The fixed fixture entry point is never executed.
$fixture='C:\SkillholdAcceptance\pairing\fixtures\pairing-native.ps1'
$tokens=$null;$parseErrors=$null
$ast=[Management.Automation.Language.Parser]::ParseFile($fixture,[ref]$tokens,[ref]$parseErrors)
if($parseErrors.Count){throw 'Fixture refused.'}
foreach($name in @('Assert-PairingPath','Read-PairingRequest','Get-PairingState','Get-PairingEnrollmentCount')) {
    $nodes=@($ast.FindAll({param($n) $n -is [Management.Automation.Language.FunctionDefinitionAst] -and $n.Name -ceq $name},$true))
    if($nodes.Count -ne 1){throw 'Fixture refused.'}
    $definition=$nodes[0].Extent.Text
    # Change only the evidence destination, retaining sealed request validation.
    if($name -ceq 'Read-PairingRequest'){$definition=$definition.Replace("'\result.json'","'\diagnostic.json'")}
    . ([scriptblock]::Create($definition))
}
$null=Assert-PairingPath $fixture
$r=Read-PairingRequest $RequestPath $OutputPath
$runRoot='C:\SkillholdAcceptance\pairing\'+$r.runId
if((Assert-PairingPath $RequestPath) -ine ($runRoot+'\request.json')){throw 'Original request path refused.'}
$result=@{schemaVersion=1;sourceEvidence=@{runId=$r.runId;case=$r.case};startedUtc=[DateTime]::UtcNow.ToString('o');completedUtc=$null;status='UNVERIFIED';reason='inspection-incomplete';roots=@();observations=@{trayPresent=$true;scopedAgentCount=0;enrollmentCount=0;inventoryComplete=$false};cleanupComplete=$false}
$mutex=$null;$held=$false;$watchdog=$null;$verified=$false;$exited=$false;$packageRoot=$null
try {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class PairingInspectNative {
 [DllImport("user32.dll")] static extern IntPtr OpenInputDesktop(uint f,bool i,uint a);
 [DllImport("user32.dll")] static extern bool SwitchDesktop(IntPtr d);
 [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern IntPtr FindWindow(string c,string t);
 [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h,out uint p);
 [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
 public static bool Unlocked(){var d=OpenInputDesktop(0,false,0x100);if(d==IntPtr.Zero)return false;try{return SwitchDesktop(d);}finally{CloseDesktop(d);}}
 public static System.Threading.Timer Watch(){return new System.Threading.Timer(s=>Environment.Exit(2),null,90000,System.Threading.Timeout.Infinite);}
}
'@
    $watchdog=[PairingInspectNative]::Watch()
    $deadline=[DateTime]::UtcNow.AddSeconds(80)
    $identity=[Security.Principal.WindowsIdentity]::GetCurrent()
    $session=[Diagnostics.Process]::GetCurrentProcess().SessionId
    $computer=Get-CimInstance Win32_ComputerSystem -ErrorAction Stop
    if($computer.Model -cne 'Virtual Machine' -or $computer.Manufacturer -cne 'Microsoft Corporation' -or $env:USERNAME -cne 'agent'){throw 'Guest refused.'}
    $explorers=@(Get-CimInstance Win32_Process -Filter "Name='explorer.exe'" -ErrorAction Stop | Where-Object {$_.SessionId -eq $session} | ForEach-Object {Invoke-CimMethod -InputObject $_ -MethodName GetOwnerSid -ErrorAction Stop} | Where-Object {$_.ReturnValue -eq 0 -and $_.Sid -eq $identity.User.Value})
    if($session -eq 0 -or -not [Environment]::UserInteractive -or $explorers.Count -eq 0 -or -not [PairingInspectNative]::Unlocked()){$result.status='NEEDS_HUMAN';$result.reason='matching-unlocked-interactive-session-required';throw 'Gate.'}
    if([Threading.Thread]::CurrentThread.GetApartmentState() -ne 'MTA'){throw 'Apartment refused.'}
    $mutex=[Threading.Mutex]::new($false,('Global\SkillholdAcceptance-Action-'+$identity.User.Value))
    try{$held=$mutex.WaitOne(0)}catch [Threading.AbandonedMutexException]{$held=$true}
    if(-not $held){$result.reason='desktop-busy';throw 'Gate.'}
    $packages=@(Get-AppxPackage -Name Skillhold.Development -ErrorAction Stop)
    if($packages.Count -ne 1){throw 'Package refused.'}
    $packageRoot=(Assert-PairingPath $packages[0].InstallLocation)+'\'
    if(-not $r.executable.StartsWith($packageRoot,[StringComparison]::OrdinalIgnoreCase)){throw 'Package refused.'}
    function Get-OwnedTray {
        $p=@(Get-CimInstance Win32_Process -Filter "ProcessId=$TrayProcessId" -ErrorAction Stop)
        if($p.Count -eq 0){return $null}
        if($p.Count -ne 1 -or $p[0].ExecutablePath -ine $r.executable -or $p[0].SessionId -ne $session -or -not (Test-InspectCommandLine $p[0].CommandLine $r.configRoot)){throw 'Owner refused.'}
        $owner=Invoke-CimMethod -InputObject $p[0] -MethodName GetOwnerSid -ErrorAction Stop
        if($owner.ReturnValue -ne 0 -or $owner.Sid -cne $identity.User.Value){throw 'Owner refused.'}
        return $p[0]
    }
    $original=Get-OwnedTray
    if($null -eq $original){$verified=$true;$exited=$true;$result.status='OBSERVED';$result.reason='tray-already-absent';throw 'Owner absent.'}
    $creation=$original.CreationDate;$verified=$true
    Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes
    function Assert-OwnedDesktop {
        if([DateTime]::UtcNow -ge $deadline){throw 'Deadline.'}
        if(-not [PairingInspectNative]::Unlocked()){$result.status='NEEDS_HUMAN';$result.reason='desktop-locked';throw 'Gate.'}
        $current=Get-OwnedTray
        if($null -eq $current -or $current.CreationDate -ne $creation){throw 'Owner changed.'}
    }
    function Test-OwnedRoot($Root) {
        [uint32]$nativeOwner=0
        return $Root.Current.ProcessId -eq $TrayProcessId -and $Root.Current.NativeWindowHandle -ne 0 -and [PairingInspectNative]::GetWindowThreadProcessId([IntPtr]::new($Root.Current.NativeWindowHandle),[ref]$nativeOwner) -ne 0 -and $nativeOwner -eq $TrayProcessId
    }
    function Get-OwnedRoots {
        return [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children,[System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty,$TrayProcessId))
    }
    function Get-BoundedChildren($Root) {
        $walker=[System.Windows.Automation.TreeWalker]::RawViewWalker
        $stack=[Collections.Generic.Stack[object]]::new();$stack.Push($Root);$items=[Collections.Generic.List[object]]::new()
        while($stack.Count -and $items.Count -lt 128){
            if([DateTime]::UtcNow -ge $deadline){throw 'Deadline.'}
            $node=$stack.Pop()
            if($node.Current.ProcessId -ne $TrayProcessId){continue}
            if($node.Current.NativeWindowHandle -ne 0 -and -not (Test-OwnedRoot $node)){continue}
            if($node -ne $Root){$items.Add($node)}
            if($items.Count -ge 128){break}
            $child=$walker.GetFirstChild($node);$siblings=0
            while($null -ne $child -and $siblings -lt 128 -and $stack.Count -lt 128){$stack.Push($child);$child=$walker.GetNextSibling($child);$siblings++}
        }
        return $items.ToArray()
    }
    $startupOk=$null;$startupRoot=$null;$cancel=$null;$cancelRoot=$null;$rootCount=0
    foreach($root in (Get-OwnedRoots)) {
        if($rootCount -ge 16){break}
        if(-not (Test-OwnedRoot $root)){continue};$rootCount++
        $rootName='other';if($root.Current.Name -ceq 'Skillhold'){$rootName='Skillhold'}elseif($root.Current.Name -ceq 'Set up Skillhold'){$rootName='setup'}
        $nativeClass='other';if($root.Current.ClassName -ceq '#32770'){$nativeClass='known-dialog'}elseif($root.Current.ClassName -cin @('WinUIDesktopWin32WindowClass','Microsoft.UI.Content.DesktopChildSiteBridge')){$nativeClass='WinUI'}
        $records=@();$failure=$false;$ok=$null
        foreach($element in (Get-BoundedChildren $root)) {
            $type='other';$programmatic=$element.Current.ControlType.ProgrammaticName
            if($programmatic -cin @('ControlType.Button','ControlType.Text','ControlType.Edit','ControlType.CheckBox','ControlType.Window','ControlType.Pane','ControlType.Menu','ControlType.MenuItem','ControlType.Group','ControlType.TitleBar')){$type=$programmatic.Substring(12)}
            $text=@{kind='other';hresults=@()};if($type -cin @('Text','Pane')){$text=Get-InspectText $element.Current.Name}
            if($text.kind -ceq 'startup-failure'){$failure=$true}
            $records+=@{controlType=$type;automationId=(Get-InspectId $element.Current.AutomationId);name=(Get-InspectLabel $element.Current.Name);text=$text}
            if($type -ceq 'Button' -and $element.Current.Name -ceq 'OK'){$ok=$element}
            if($type -ceq 'Button' -and $element.Current.AutomationId -ceq 'Cancel'){$cancel=$element;$cancelRoot=$root}
        }
        $result.roots+=@{rootName=$rootName;nativeClass=$nativeClass;descendants=$records}
        if($failure -and $rootName -ceq 'Skillhold' -and $nativeClass -ceq 'known-dialog'){$startupOk=$ok;$startupRoot=$root}
    }
    $result.status='OBSERVED';$result.reason='owned-roots-observed'
    Assert-OwnedDesktop
    if($null -ne $startupRoot){
        if($null -eq $startupOk -or -not (Test-OwnedRoot $startupRoot) -or $startupOk.Current.ProcessId -ne $TrayProcessId){throw 'Dialog changed.'}
        $startupOk.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    }
    else {
        if($null -ne $cancel){
            if(-not (Test-OwnedRoot $cancelRoot) -or $cancel.Current.ProcessId -ne $TrayProcessId){throw 'Cancel changed.'}
            $cancel.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        }
        Assert-OwnedDesktop
        $callback=[PairingInspectNative]::FindWindow(('Skillhold.Tray.'+$TrayProcessId),'Skillhold tray callback');[uint32]$nativeOwner=0
        if($callback -ne [IntPtr]::Zero -and [PairingInspectNative]::GetWindowThreadProcessId($callback,[ref]$nativeOwner) -ne 0 -and $nativeOwner -eq $TrayProcessId){
            if(-not [PairingInspectNative]::PostMessage($callback,0x8001,[IntPtr]::new(-1),[IntPtr]::new(0x007B))){throw 'Callback refused.'}
            $until=[DateTime]::UtcNow.AddSeconds(3);$quitInvoked=$false
            do {
                Assert-OwnedDesktop
                foreach($menu in (Get-OwnedRoots)) {
                    if(-not (Test-OwnedRoot $menu)){continue}
                    foreach($item in (Get-BoundedChildren $menu)) {
                        if($item.Current.ControlType -eq [System.Windows.Automation.ControlType]::MenuItem -and $item.Current.Name -ceq 'Quit tray'){$item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke();$quitInvoked=$true;break}
                    }
                    if($quitInvoked){break}
                }
                if($quitInvoked){break};Start-Sleep -Milliseconds 100
            }while([DateTime]::UtcNow -lt $until)
        }
    }
    $until=[DateTime]::UtcNow.AddSeconds(5)
    do {if($null -eq (Get-OwnedTray)){$exited=$true;break};Start-Sleep -Milliseconds 100}while([DateTime]::UtcNow -lt $until)
}catch {
    # Never serialize exception messages, raw UI properties or process metadata.
    if($result.reason -ceq 'owned-roots-observed'){$result.status='UNVERIFIED';$result.reason='cleanup-incomplete'}
}finally {
    if($verified -and $held){
        try {
            $present=@(Get-CimInstance Win32_Process -Filter "ProcessId=$TrayProcessId" -ErrorAction Stop).Count -gt 0
            $result.observations.trayPresent=$present
            $result.observations.enrollmentCount=Get-PairingEnrollmentCount $r.configRoot
            $allAgents=@(Get-CimInstance Win32_Process -Filter "Name='Skillhold.Agent.exe'" -ErrorAction Stop)
            foreach($agent in $allAgents){if(-not $agent.ExecutablePath -or -not $agent.CommandLine){throw 'Agent inventory unavailable.'}}
            $agents=@($allAgents | Where-Object {$_.ExecutablePath.StartsWith($packageRoot,[StringComparison]::OrdinalIgnoreCase) -and (Test-InspectCommandLine $_.CommandLine $r.configRoot)})
            $result.observations.scopedAgentCount=$agents.Count
            $result.observations.inventoryComplete=$true
            $result.cleanupComplete=Test-InspectCleanup $exited $present $agents.Count $result.observations.enrollmentCount $true
            if(-not $result.cleanupComplete -and $result.status -cne 'NEEDS_HUMAN'){$result.status='UNVERIFIED';$result.reason='owner-or-scoped-state-remains'}
        }catch{$result.status='UNVERIFIED';$result.reason='inventory-incomplete'}
    }
    $result.completedUtc=[DateTime]::UtcNow.ToString('o')
    try {
        $temp=Assert-PairingPath ($OutputPath+'.tmp')
        $stream=[IO.File]::Open($temp,[IO.FileMode]::CreateNew,[IO.FileAccess]::Write,[IO.FileShare]::None)
        try{$bytes=[Text.UTF8Encoding]::new($false).GetBytes(($result|ConvertTo-Json -Depth 10));$stream.Write($bytes,0,$bytes.Length)}finally{$stream.Dispose()}
        [IO.File]::Move($temp,$OutputPath)
    }finally{if($held){$mutex.ReleaseMutex()};if($null -ne $mutex){$mutex.Dispose()};if($null -ne $watchdog){$watchdog.Dispose()}}
}
