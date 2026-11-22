# WinUI lifetime probe

This isolated executable uses real XAML compilation, WinUI 3, native tray callbacks,
AppInstance redirection, App SDK notifications and one synthetic CurrentUserOnly
named-pipe server. It does not pair, start an agent, open product pipes, inspect
credentials, change StartupTask or touch skill folders. The two windows reuse the
same compiled XAML class with independent state. Closing hides their retained HWNDs.
The synthetic startup checkbox changes no Windows setting.

## Build and run on disposable Windows x64

Use the repository's .NET SDK 10.0.404, Visual Studio Windows application development
build tools and Windows SDK 10.0.26100.0. Both project target and supported OS
minimum stay 10.0.19041.0. App SDK is pinned to stable 2.5.1. Install the matching
WinUI C# XAML build tooling; a .NET-only Linux cross-build is insufficient.
From repository root, Windows PowerShell 5.1 or later:

```powershell
& .\tests\native-windows\winui-probe\run.ps1 -BuildOnly
& .\tests\native-windows\winui-probe\run.ps1
```

Restore writes a probe-local `packages.lock.json`. Retain its successful native
resolution with evidence before migration. After native XAML publish, the script
uses Windows SDK MakePri to inspect every published PRI and requires named App
and ProbeWindow resources. XBF candidates can be embedded in an assembly PRI;
loose XBF files and a particular PRI filename are not required.
No `EnableCoreMrtTooling=false`, XAML exclusion or hand-written InitializeComponent
is allowed. Artifacts and binlogs remain ignored. Binlogs can contain local paths;
review them before sharing. The app's event text contains only synthetic event
names, PID/thread, icon size and notification state, never activation arguments.

The probe is unpackaged/self-contained to separate UI/lifetime feasibility from
Stage 10 MSIX integration. Copy the complete publish directory to a clean VM,
not just the exe. Successful unpackaged execution does not establish packaged
notification COM identity, root launcher or MSIX resource deployment.

## Record each experiment

Record OS edition/build, SDK/VS versions, App SDK resolved version, command and
exit code, artifact SHA256, screenshots and observed PIDs. Use Windows 11 and a
Windows 10 build 19041 baseline. Every item below is currently UNRUN.

1. Build and launch. Inspect both windows. Close both with X/Alt+F4, wait, reopen
   from the tray. PID and HWNDs must stay the same; exactly one icon and one
   synthetic broker remain. Use Spy++ or equivalent to record HWNDs. Edit an
   address before hiding and confirm retained text after reopening.
2. Start the same published exe ten times concurrently. Exactly one owner PID,
   icon and broker must survive. Each redirected launch must appear in event
   text. Repeat while both windows are hidden and during initial startup. Repeat
   near Quit; a failed redirection must be visible as failure, never reported as
   accepted delivery. The current probe shows initialization failure for inspection;
   a production retry/exit handoff is still required before migration acceptance.
3. Win+B, select the icon, Enter opens status. Shift+F10 opens its context menu;
   arrow keys, mnemonic letters, Enter and Escape must work. Inspect focus return,
   menu dismissal and absence of a stray taskbar button. Mouse menu and double-click
   must also work. Record callback codes, including NIN_SELECT/NIN_KEYSELECT and
   WM_CONTEXTMENU. A missing keyboard callback is a failure.
4. Restart Windows Explorer through Task Manager in the disposable VM. TaskbarCreated
   must re-add exactly one icon and reset version 4. Repeat several times. Check
   hide/reopen and keyboard menu afterwards. Quit removes the icon immediately,
   releases native HWND/icon/menu/class and pipe, and exits the process. Restart
   must acquire the owner key. Inspect process handle/GDI counts over 100 menu and
   hide/show cycles for leaks. Crash recovery is distinct from orderly cleanup.
5. Test 100/150/200% scale and mixed-DPI monitor moves, taskbar on each monitor,
   negative screen coordinates, light/dark/high contrast, text scaling, Narrator,
   small work area and keyboard focus. The bridge loads a private system icon at
   its callback HWND's DPI and reloads on setting/DPI messages. That invisible
   HWND does not track the taskbar monitor yet. If the icon is blurry on mixed-DPI
   taskbars, record failure and add taskbar-monitor DPI selection before product
   adoption. Production needs the branded 16/32-pixel resource and larger variants.
6. Send a test toast, click while warm and with both windows hidden. Send another,
   terminate the process through Task Manager without uninstalling registration,
   then click the retained toast. Record actual activation kind and callback order;
   do not assume cold activation is Launch or AppNotification. Check Windows
   disabled notifications and quiet settings. Repeat duplicate launches while
   clicking notifications. No notification argument is logged. Secondary-process
   Register behavior and registration persistence are explicit native gates.
7. Connect to the synthetic pipe using a disposable same-user client. Its name is
   `Skillhold.WinUiProbe.` plus uppercase SHA256 of UTF8 `SID|full executable path`.
   It returns `synthetic-probe-owner` and closes. A different Windows user must be
   rejected. Repeated connections should still work; quit must cancel a waiting
   connection. This verifies the probe pipe only, not the product broker ACL/ACKs.
8. Keep an unrelated synthetic long-running process alive, quit the probe and
   verify that process survives. The probe never starts/stops the real agent.
   Later product acceptance must verify distinct actual UI/agent PIDs and real
   sync continuing after Quit, with disposable enrollment and roots.

## Migration gates outside this executable

The packaging worker must run the same experiments with the unchanged Stage 10
full-trust identity, root executable and COM/toast declarations, isolated UI/
agent/updater payloads, and Windows 10 minimum. Verify all XBF/PRI/native DLLs
survive publish/layout and dependencies on a clean VM. Test Start-menu, startup,
argumentless and notification activation with retained custom roots across an
increasing-version package update. Use existing TrayActivationStore validation;
missing/corrupt context fails with repair guidance without rewriting enrollment.

The UI worker retains the pairing startup default and Windows policy states,
independent session-agent launch, cancel/timeout/retry, Development HTTP guard,
status and notification preferences. Reuse existing current-user broker,
deduplication, catch-up and ACK behavior. Neither the synthetic pipe nor toast
proves those contracts. Native DPAPI, second-user product IPC, install/repair/
upgrade/uninstall, signing/trust, updater interruption/recovery and all previous
Stage 06/07/08/10 production gates remain open.

## Investigation checks on Linux, 2026-10-20

Base `0341fd18515c1397ced2ed4832a246532844c37d` contains merged Stage 10
`f351bf5d8bbf2584ac3a4328f8aa114a994dc111`, verified with
`git merge-base --is-ancestor`. No product source or existing project was edited.

- `dotnet format whitespace tests/native-windows/winui-probe --folder --verbosity quiet`
  passed, followed by its `--verify-no-changes` check.
- Prettier check passed for this guide and ADR-0012. Python ElementTree parsed
  both XAML files, the project and native application manifest; the ADR's local
  probe-guide link resolved. These are syntax checks, not XAML compilation.
- `dotnet build tests/native-windows/winui-probe/WinUiProbe.csproj --no-restore --nologo`
  failed as expected with NETSDK1100 on Linux. No Windows build success is claimed.
- `dotnet msbuild tests/native-windows/winui-probe/WinUiProbe.csproj -t:RequireWindows --nologo`
  emitted the explicit native-Windows-required error. The guard works independently
  of Windows framework resolution. `git diff --check` passed.
- PowerShell is unavailable on this host. `run.ps1` parsing/execution, native
  restore/lock resolution, real XAML compilation and every desktop experiment
  remain unrun. Full product suites were not rerun for this isolated investigation.
