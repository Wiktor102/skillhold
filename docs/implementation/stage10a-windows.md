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

## Runnable Windows checks

The isolated Windows jobs compile/publish product XAML and the bounded WinUI
probe. The native workflow uses its existing disposable signing setup, packages
and verifies the MSIX, then runs:

```powershell
powershell.exe -NoProfile -File install/windows/msix/test-native.ps1 -PackagePath C:\test\skillhold.msix -DisposableAccount
```

This requires a disposable Windows account without Skillhold state or running
product processes. It retains signature-tamper rejection, install/reinstall and
external sentinel preservation checks. Installed root-apphost process acceptance
loads a real first-run window, closes/reopens it and checks one owner after
argumentless, explicit-root, `--startup` and toast-marker duplicates. It uses
isolated temporary roots and never pairs, changes startup or accesses skills.
It cleans its own new state. The external sentinel alone does not establish
preservation of real enrolled state. A startup flag or toast marker does not
establish real StartupTask/COM activation. CI desktop availability can fail;
that failure must remain visible, not become a skipped success.

For an already paired disposable setup with synthetic skills, run:

```powershell
$tray = Join-Path (Get-AppxPackage -Name Skillhold.Development).InstallLocation Skillhold.Tray.exe
powershell.exe -NoProfile -File install/windows/msix/test-desktop.ps1 -Executable $tray -ConfigRoot C:\test\config -DataRoot C:\test\data -AgentProcessId 1234 -EvidencePath C:\test\acceptance.json -DisposableAccount
```

This guided run checks duplicate process ownership and the separate agent PID,
and requires observations for real close/reopen/Quit, warm/cold toast activation,
continuing sync, startup, accessibility and Explorer behavior. Enter UNVERIFIED
for unavailable observations. The report records operator evidence, not automated
proof of its correctness. Keep screenshots and server/device revision/hash evidence
beside the report. Use only disposable accounts, signing inputs and synthetic
skills; never enroll a real computer for these tests.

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
- PowerShell is unavailable on this Linux host. Native scripts are parsed in Windows CI; no local PowerShell parse or execution is claimed.

All unresolved Stage 06 through Stage 10 and production publication gates remain
open. Coordinator records combined validation and handoff; no release was published.
