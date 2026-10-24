param([Parameter(Mandatory = $true)][string]$OutputPath, [Parameter(Mandatory = $true)][guid]$RunId)
. (Join-Path $PSScriptRoot 'common.ps1')
$status = 'FAIL'
$reason = 'Synthetic native UIA check failed.'
$checks = @()
$evidence = @()
$desktopOwner = $null
$desktopOwned = $false
$childApartmentState = [Threading.Thread]::CurrentThread.GetApartmentState().ToString()
$stage = 'guest-validation'
try {
    $computer = Get-CimInstance Win32_ComputerSystem
    if ($computer.Model -ne 'Virtual Machine' -or $computer.Manufacturer -ne 'Microsoft Corporation') { throw 'Dedicated Hyper-V guest required.' }
    $stage = 'desktop-helper-compile'
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class GuestDesktop {
    private static System.Threading.Timer watchdog = new System.Threading.Timer(s => Environment.Exit(2), null, 125000, System.Threading.Timeout.Infinite);
    [DllImport("user32.dll", SetLastError=true)] public static extern IntPtr OpenInputDesktop(uint flags, bool inherit, uint access);
    [DllImport("user32.dll")] public static extern bool SwitchDesktop(IntPtr desktop);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);
    public static bool IsUnlocked() {
        IntPtr desktop = OpenInputDesktop(0, false, 0x0100);
        if (desktop == IntPtr.Zero) return false;
        try { return SwitchDesktop(desktop); } finally { CloseDesktop(desktop); }
    }
}
'@
    $stage = 'desktop-validation'
    if ([Diagnostics.Process]::GetCurrentProcess().SessionId -eq 0 -or -not [Environment]::UserInteractive -or -not [GuestDesktop]::IsUnlocked()) {
        $status = 'NEEDS_HUMAN'
        $reason = 'Sign in and unlock the dedicated guest desktop, then submit a new runId.'
    } else {
        $checks += @{ name = 'unlocked-interactive-desktop'; passed = ($childApartmentState -ceq 'MTA'); observed = @{ sessionId = [Diagnostics.Process]::GetCurrentProcess().SessionId; childApartmentState = $childApartmentState } }
        if ($childApartmentState -cne 'MTA') { throw 'UIA client requires MTA.' }
        $stage = 'desktop-ownership'
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User.Value
        $desktopOwner = [Threading.Mutex]::new($false, ('Global\SkillholdAcceptance-Action-' + $sid))
        try { $desktopOwned = $desktopOwner.WaitOne(0) } catch [Threading.AbandonedMutexException] { $desktopOwned = $true }
        if (-not $desktopOwned) { throw 'Previous synthetic action still owns the desktop.' }
        $stage = 'window-helper-compile'
        Add-Type -AssemblyName System.Drawing, UIAutomationClient, UIAutomationTypes
        # The non-UI MTA client calls UIA; a separate STA thread owns the standard dialog.
        Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @'
using System;
using System.Threading;
using System.Text;
using System.Runtime.InteropServices;
public static class SyntheticWindow {
    public static volatile IntPtr Handle;
    private static string title;
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern int MessageBoxW(IntPtr owner, string text, string caption, uint type);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern IntPtr FindWindowW(string className, string windowName);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint processId);
    [DllImport("user32.dll")] private static extern IntPtr GetDlgItem(IntPtr parent, int id);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr child);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr child, uint flags);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, ExactSpelling=true)] private static extern int GetClassNameW(IntPtr hwnd, StringBuilder className, int maximumCount);
    public static string VerifiedClassName(IntPtr child) {
        IntPtr parent = Handle;
        if (!IsOwned(parent) || !IsOwned(child) || child == parent || GetAncestor(child, 2) != parent) return null;
        StringBuilder className = new StringBuilder(256);
        if (GetClassNameW(child, className, className.Capacity) == 0) return null;
        return String.Equals(className.ToString(), "Static", StringComparison.Ordinal) ? className.ToString() : null;
    }
    public static bool IsOwnedStaticControl(IntPtr child) {
        return VerifiedClassName(child) != null;
    }
    public static IntPtr GetOwnedTextHandle() {
        IntPtr parent = Handle;
        if (!IsOwned(parent)) return IntPtr.Zero;
        IntPtr child = GetDlgItem(parent, 65535);
        return IsOwnedStaticControl(child) && GetParent(child) == parent ? child : IntPtr.Zero;
    }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool UpdateWindow(IntPtr hwnd);
    private static bool IsOwned(IntPtr hwnd) {
        uint processId;
        return hwnd != IntPtr.Zero && GetWindowThreadProcessId(hwnd, out processId) != 0 &&
            processId == (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
    }
    public static bool FindOwnHandle() {
        IntPtr hwnd = FindWindowW("#32770", title);
        if (!IsOwned(hwnd)) return false;
        // Only this process's verified dialog is shown or updated. No input is sent.
        ShowWindow(hwnd, 5);
        UpdateWindow(hwnd);
        Handle = hwnd;
        return true;
    }
    public static bool Capture(string path) {
        IntPtr hwnd = Handle;
        Rect rect;
        if (!IsOwned(hwnd) || !GetWindowRect(hwnd, out rect)) return false;
        long width = (long)rect.Right - rect.Left, height = (long)rect.Bottom - rect.Top;
        if (width < 1 || height < 1 || width > 4096 || height > 4096) return false;
        using (System.Drawing.Bitmap bitmap = new System.Drawing.Bitmap((int)width, (int)height))
        using (System.Drawing.Graphics graphics = System.Drawing.Graphics.FromImage(bitmap)) {
            IntPtr dc = graphics.GetHdc();
            bool captured;
            try { captured = PrintWindow(hwnd, dc, 0); } finally { graphics.ReleaseHdc(dc); }
            if (captured) bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
            return captured;
        }
    }
    public static void Start(string text) {
        title = "Skillhold acceptance dialog " + text;
        Thread thread = new Thread(() => MessageBoxW(IntPtr.Zero, text, title, 0));
        thread.IsBackground = true; thread.SetApartmentState(ApartmentState.STA); thread.Start();
    }
}
'@
        $expected = 'Skillhold synthetic ' + $RunId.ToString('D')
        $stage = 'window-start'
        [SyntheticWindow]::Start($expected)
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        while (-not [SyntheticWindow]::FindOwnHandle() -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 100 }
        if ([SyntheticWindow]::Handle -eq [IntPtr]::Zero) { throw 'No synthetic handle.' }
        $stage = 'uia-window-discovery'
        $condition = [System.Windows.Automation.PropertyCondition]::new([System.Windows.Automation.AutomationElement]::ProcessIdProperty, [int]$PID)
        $windows = [System.Windows.Automation.AutomationElement]::RootElement.FindAll([System.Windows.Automation.TreeScope]::Children, $condition)
        $window = $null
        foreach ($candidate in $windows) {
            if ($candidate.Current.NativeWindowHandle -eq [SyntheticWindow]::Handle.ToInt32()) { $window = $candidate; break }
        }
        if ($null -eq $window) { throw 'No matching top-level native window.' }
        $checks += @{ name = 'native-window-pid-handle'; passed = $true; observed = @{ processId = [int]$PID; nativeWindowHandle = $window.Current.NativeWindowHandle } }
        $stage = 'uia-label-discovery'
        $observedName = $null
        $observedType = $null
        $observedHandle = 0
        $ownerVerified = $false
        $observedClass = $null
        $locator = 'owned-subtree'
        $summary = @{ count = 0; inspectedCount = 0; truncated = $false; elements = @(); childApartmentState = $childApartmentState }
        # Insert the known failed check before any provider call, so exceptions retain safe evidence.
        $labelCheck = @{ name = 'uia-synthetic-label-text'; passed = $false; observed = $summary }
        $checks += $labelCheck
        $deadline = [DateTime]::UtcNow.AddSeconds(5)
        do {
            $descendants = $window.FindAll([System.Windows.Automation.TreeScope]::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
            $summary.count = $descendants.Count
            $summary.inspectedCount = [Math]::Min(64, $descendants.Count)
            $summary.truncated = $descendants.Count -gt 64
            $summary.elements = @()
            for ($index = 0; $index -lt $summary.inspectedCount; $index++) {
                $current = $descendants[$index].Current
                $name = $current.Name
                $type = $current.ControlType
                $exact = $name -ceq $expected
                $nativeHandle = [int]$current.NativeWindowHandle
                $ownedStatic = [SyntheticWindow]::IsOwnedStaticControl([IntPtr]::new($nativeHandle))
                $summary.elements += @{ controlType = $type.ProgrammaticName; nameLength = $name.Length; nameExactMatch = $exact; ownedStatic = $ownedStatic }
                if ($exact -and $ownedStatic -and ($type -eq [System.Windows.Automation.ControlType]::Text -or $type -eq [System.Windows.Automation.ControlType]::Pane)) {
                    $observedName = $name; $observedType = $type
                    $observedHandle = $nativeHandle; $ownerVerified = $ownedStatic
                    $observedClass = [SyntheticWindow]::VerifiedClassName([IntPtr]::new($nativeHandle))
                }
            }
            if ($null -ne $observedName) { break }
            # Win32 only locates a verified owned child. UIA alone supplies the verdict.
            $textHandle = [SyntheticWindow]::GetOwnedTextHandle()
            if ($textHandle -ne [IntPtr]::Zero) {
                $summary.locator = 'owned-dialog-item-65535'
                $current = [System.Windows.Automation.AutomationElement]::FromHandle($textHandle).Current
                $name = $current.Name
                $type = $current.ControlType
                $nativeHandle = [int]$current.NativeWindowHandle
                $ownedStatic = [SyntheticWindow]::IsOwnedStaticControl([IntPtr]::new($nativeHandle))
                $summary.handleCandidate = @{ controlType = $type.ProgrammaticName; nameLength = $name.Length; nameExactMatch = ($name -ceq $expected); ownedStatic = $ownedStatic }
                if ($name -ceq $expected -and $ownedStatic -and ($type -eq [System.Windows.Automation.ControlType]::Text -or $type -eq [System.Windows.Automation.ControlType]::Pane)) {
                    $observedName = $name; $observedType = $type; $locator = 'owned-dialog-item-65535'
                    $observedHandle = $nativeHandle; $ownerVerified = $ownedStatic
                    $observedClass = [SyntheticWindow]::VerifiedClassName([IntPtr]::new($nativeHandle))
                    break
                }
            }
            Start-Sleep -Milliseconds 100
        } while ([DateTime]::UtcNow -lt $deadline)
        if ($null -eq $observedName -or $observedName -cne $expected -or ($observedType -ne [System.Windows.Automation.ControlType]::Text -and $observedType -ne [System.Windows.Automation.ControlType]::Pane) -or -not $ownerVerified -or $observedHandle -eq 0 -or $observedClass -cne 'Static') { throw 'Synthetic text mismatch.' }
        $stage = 'desktop-revalidation'
        if (-not [GuestDesktop]::IsUnlocked()) {
            $status = 'NEEDS_HUMAN'; $reason = 'Desktop became unavailable during the check.'
        } else {
            $labelCheck.passed = $true
            $labelCheck.observed = @{ name = $observedName; controlType = $observedType.ProgrammaticName; controlClass = $observedClass; nativeControlHandle = [int]$observedHandle; ownerVerified = [bool]$ownerVerified; locator = $locator; childApartmentState = $childApartmentState; subtree = $summary }
            $status = 'PASS'; $reason = 'Own synthetic native window and descendant text observed through UIA.'
        }
    }
} catch {
    # Fixed text avoids disclosing arbitrary API exceptions, paths or desktop content.
    $category = 'operation-failed'
    if ($_.Exception -is [TimeoutException]) { $category = 'timeout' }
    elseif ($_.Exception -is [UnauthorizedAccessException]) { $category = 'access-denied' }
    elseif ($_.Exception -is [System.Management.Automation.RuntimeException]) { $category = 'script-operation-failed' }
    $line = [int]$_.InvocationInfo.ScriptLineNumber
    $status = 'FAIL'; $reason = 'Synthetic native UIA check failed at {0} ({1}, line {2}).' -f $stage, $category, $line
} finally {
    if ($status -eq 'FAIL' -and ('SyntheticWindow' -as [type]) -and [GuestDesktop]::IsUnlocked()) {
        try {
            if ([SyntheticWindow]::Capture((Join-Path (Split-Path -Parent $OutputPath) 'synthetic-window.png'))) { $evidence = @('synthetic-window.png') }
        } catch { }
    }
    Write-AtomicJson $OutputPath @{ status = $status; reason = $reason; checks = $checks; evidence = $evidence }
    if ($desktopOwned) { $desktopOwner.ReleaseMutex() }
    if ($null -ne $desktopOwner) { $desktopOwner.Dispose() }
}
# Exit tears down the synthetic dialog thread even when UIA failed.
[Environment]::Exit(0)
