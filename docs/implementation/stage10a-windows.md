# Stage 10A Windows build and acceptance

Implementation base is `0341fd18515c1397ced2ed4832a246532844c37d` on
`t3/implement-stage-10a`. This work follows ADR-0012 and preserves ADR-0011's
full-trust MSIX identity, publisher separation, toast COM class, startup task,
Windows 10 build 19041 minimum, retained state and native update rules.
No signing trust was changed and no Windows package was installed on the Linux
implementation host. Native acceptance remains unverified.

## Build and payload

Use .NET 10.0.112, Windows x64, Windows SDK 10.0.26100 with MakePri, MakeAppx
and SignTool, and Visual Studio WinUI C# XAML tools. Windows App SDK stays at
2.5.1. `Skillhold.Tray.csproj` uses real `UseWinUI=true`, App.xaml compilation,
self-contained .NET and App SDK deployment. Custom Program owns STA startup
and AppInstance routing; `DISABLE_XAML_GENERATED_MAIN` prevents a second Main.
The UI worker owns Program/App/XAML and app.manifest. Packaging never edits them.
Linux native builds fail explicitly. Portable solution builds/tests exclude this
project and retain the portable tray-helper tests.

The root `Skillhold.Tray.exe` apphost still targets `tray/Skillhold.Tray.dll`.
Agent files stay at root; tray and updater runtimes remain in `tray/` and
`updater/`. Packaging copies the entire published tray tree, validates native
WinUI files, and mirrors PRI and resource files at root for executable/package
resource lookup. It refuses conflicting resource bytes. It does not merge UI
runtime DLLs into the agent runtime. Clean-VM process loading is still required
to establish native DLL and resource resolution with this layout.

The root apphost's embedded activation manifest must also reflect that layout.
After creating the apphost, packaging uses Windows SDK `mt.exe` to relocate its
private DLL bindings under `tray/`, validates and re-extracts the manifest, and
checks that the nested executable is unchanged. Before entering WinUI, the UI
process restricts native DLL search to application/System32/registered directories,
registers its actual managed payload directory, and explicitly loads that
directory's MrtCore resource library with `DLL_LOAD_DIR | DEFAULT_DIRS`. The
directory registration and module remain until process exit for delayed loads.
Help returns before this setup. No PATH or current-directory change is required.

[Microsoft's MakePri reference](https://learn.microsoft.com/en-us/windows/uwp/app-resources/makepri-exe-command-options)
documents native PRI dumps. Packaging runs `makepri dump /dt detailed` and
requires a compiled `.xbf` NamedResource for each product XAML source. PRI may
embed XBF data, so loose XBF files are optional. The pinned SDK's local
`Microsoft.UI.Xaml.Markup.Compiler.interop.targets` computes PriIndexName from
TargetName for unpackaged managed projects; verification accepts assembly-named
indexes as well as resources.pri. No source-XAML presence check substitutes for
compilation. Import validates native runtime files, nonempty PRI, matching root
resource copies and the existing declared managed/native dependencies. It never
rewrites signed MSIX bytes. Portable synthetic tests verify structural rejection,
not genuine PRI parsing or Windows signatures.

Both WinUI projects explicitly include the generated application PRI in .NET
publish output. Native build output alone is insufficient: the unpackaged
MrtCore tooling can generate the index without copying it during publish.
The 2026-10-21 [Windows follow-up](handoffs/10a.md#windows-evidence-fixes-2026-10-21)
passed local native build/publish and real MakePri checks. Installed desktop
acceptance remains a separate gate.

## Runnable Windows checks

The isolated Windows jobs compile/publish product XAML and the bounded WinUI
probe. The native workflow uses its existing disposable signing setup, packages
and verifies the MSIX, then runs:

```powershell
powershell.exe -NoProfile -File install/windows/msix/test-native.ps1 -PackagePath C:\test\skillhold.msix -DisposableAccount
```

This requires a disposable Windows account without Skillhold state or running
product processes. It retains signature-tamper rejection, install/reinstall and
external sentinel preservation checks. Installed root-apphost acceptance first
checks that `--help` and `-h` show help and exit without creating application state
or starting a resident owner or agent. It then loads a real first-run window,
closes/reopens it and checks one owner after
argumentless, explicit-root and `--startup` duplicates. The separate
`tests/native-windows/notification-activation-client` fixture invokes the fixed
registered COM class and its native activation callback. The Windows workflow
passes that client to warm/cold process checks, which require actual pairing
controls and retained roots. A bare notification marker has no callback payload
and is not a valid notification test. The fixture does not deliver a toast or
click a genuine notification. It uses
isolated temporary roots and never pairs, changes startup or accesses skills.
It cleans its own new state. The external sentinel alone does not establish
preservation of real enrolled state. A startup flag or toast marker does not
establish real StartupTask/COM activation. CI desktop availability can fail;
that failure must remain visible, not become a skipped success.

For an already paired disposable setup with synthetic skills, use a report in
this user's local disposable evidence directory. Start a new report per startup
state trial. Existing reports are never reset by `Session`.

```powershell
$tray = Join-Path (Get-AppxPackage -Name Skillhold.Development).InstallLocation Skillhold.Tray.exe
$report = Join-Path $env:LOCALAPPDATA 'Skillhold.DesktopAcceptance\enabled-trial.json'
powershell.exe -NoProfile -File install/windows/msix/test-desktop.ps1 -Phase Session -Executable $tray -ConfigRoot C:\test\config -DataRoot C:\test\data -AgentProcessId 1234 -EvidencePath $report -DisposableAccount
```

Replace 1234 with the separately running disposable agent PID. The session phase
records close/reopen, activation and Quit observations. Only the same-session
Quit test asserts survival of that original agent. It then relaunches preferences
so you can choose and re-read the startup state. Record the expected behavior,
package/startup identity and restrictions. Do not sign out while it is prompting.
The script saves `awaiting-signin` and exits before manual logout.

Sign out/in. Observe what Windows actually started before manually opening the
tray or starting sync. Record absence as well as presence. For a disabled-startup
trial, record that absence first, then start session sync manually to obtain a
new agent PID. Recompute `$tray` and `$report` in the new shell, then resume with
the same executable/config/data paths and the current new agent PID:

```powershell
powershell.exe -NoProfile -File install/windows/msix/test-desktop.ps1 -Phase ResumeSignIn -Executable $tray -ConfigRoot C:\test\config -DataRoot C:\test\data -AgentProcessId 5678 -EvidencePath $report -DisposableAccount
```

Resume records actual startup behavior and identity before launching the tray,
then continues accessibility and Explorer checks. It binds the checkpoint to
executable, config/data roots, user SID and phase, and requires an installation
agent started after the checkpoint. A new PID alone does not prove sign-in or
correct roots. The operator must record the actual startup state, package identity,
roots and synthetic sync evidence. No script or agent survival across logout is
promised. Fully logged-out sync remains unsupported.

Reports contain bounded JSON observations, never credentials or skill contents.
Use only filenames for screenshots, plus synthetic revision/hash evidence.
Enter `UNVERIFIED` for unavailable checks. `complete` means the guided phases
ended, not that every check passed. Malformed/mismatched reports are rejected
without rewriting them. Preserve incomplete reports for inspection; after an
interrupted run, use a fresh report and repeat the trial rather than editing or
resetting evidence. Repeat enabled/disabled and user/policy/failure cases separately.

The portable checkpoint regression suite executes the actual reader extracted
with the PowerShell parser AST, including JSON serialization/readback, binding,
phase, type, size and unchanged-file rejection cases:

```sh
POWERSHELL_EXE=/path/to/pwsh python3 -m unittest discover -s scripts/tests -p test_windows_desktop_acceptance.py
```

PowerShell 7 parsing and checkpoint tests do not validate Windows PowerShell 5.1
runtime or Windows APIs. On disposable Windows, run both phases using the shown
`powershell.exe` commands. Check invalid JSON, wrong paths/user/phase and oversized
reports reject without changing file hashes; confirm observations survive logout
and new-agent resume. Verify actual StartupTask behavior, including disabled
startup and restrictions, and mark unavailable native checks `UNVERIFIED`.

## Outstanding acceptance

All items below remain unverified on the Linux implementation host. A Windows
workflow definition is not a successful run.

- Real XAML compilation, PRI dump output, root-apphost native runtime loading,
  signed MSIX installation and clean-VM dependencies on Windows 10 build 19041
  and Windows 11.
- Both windows in light/dark/high contrast, keyboard-only pairing and tray
  actions, tab order/access keys/focus restoration, accessible names and Narrator.
  Capture screenshots at 100/150/200% DPI, text scaling, mixed-DPI monitor moves,
  small work area, long addresses/errors and off-screen recovery.
- Pairing validation, Production HTTP refusal, explicit Development bootstrap,
  approval from another device, timeout/cancel/deny/expiry/retry and no duplicate
  enrollment. Start at sign-in selected/cleared, user/policy states and independent
  startup read/change failures must preserve session sync.
- One UI/agent PID each, one icon/broker, retained roots across ordinary Start,
  real sign-in/startup, warm/cold COM notification and versioned update. Quit must
  dispose the tray while the same agent applies a synthetic peer edit. Check
  CurrentUser DPAPI, second-user IPC rejection, notification ACK/grouping/replay,
  quiet settings, preferences and catch-up on two Windows clients.
- Explorer restart, keyboard context menu, taskbar DPI changes and cleanup.
  Fully logged-out sync remains unsupported.
- Double-click installation without PowerShell 7, repeat/repair, Stage 10 upgrade,
  locked/interrupted/failed update, trust rejection, uninstall and retained
  enrollment/outbox/private files/custom roots. Keep native update checkpoints
  and manual repair limits. No automatic MSIX downgrade claim.

## Linux verification on 2026-10-20

- `dotnet restore apps/tray-windows/Skillhold.Tray.csproj -p:EnableWindowsTargeting=true --force-evaluate` passed and regenerated the tray lockfile without changing SDK 2.5.1.
- Native `dotnet build --no-restore -p:EnableWindowsTargeting=true` failed at the deliberate native-Windows guard. This is not a Windows build success.
- `python3 -m unittest discover -s scripts/tests -p test_import_windows.py` passed 15 tests.
- `python3 tests/install/test-windows-package.py` passed 8 tests; the 5 directly affected resource/staging/signing/workflow tests passed again after the final native-file checks.
- `node --test scripts/tests/dev-packages.test.mjs` passed 6 tests. Signature rejection diagnostics in its negative fixtures are expected.
- Release preparation passed 4 tests; installer/package policy passed 3 tests. Python compilation, project XML, workflow YAML and scoped Prettier checks passed.
- The original implementation had no PowerShell runtime. Review-fix validation used a temporary official PowerShell 7.6.7 binary to parse the changed acceptance scripts and execute 11 checkpoint tests, including JSON readers without DateKind support and DateTime normalization. The Windows workflow also defines these tests under Windows PowerShell 5.1. That runtime, Windows APIs and actual logout/resume remain unrun. Native CI remains blocked by billing; no remote jobs were retried.

All unresolved Stage 06 through Stage 10 and production publication gates remain
open. Coordinator records combined validation and handoff; no release was published.
