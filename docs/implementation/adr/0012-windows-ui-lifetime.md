# ADR-0012: Windows UI and tray lifetime

- Status: Accepted; Windows 11 package/root/process checks passed, remaining desktop gates open
- Date: 2026-10-20
- Exact investigation base: `0341fd18515c1397ced2ed4832a246532844c37d`
- Branch: `t3/implement-stage-10a`, shared checkout, no parent implementation stack

## Decision

Use one WinUI 3 app in `apps/tray-windows`, with one STA dispatcher and a small
owned `Shell_NotifyIcon` bridge. Keep two retained XAML windows for pairing and
status/preferences. Create their HWNDs once, cancel user close through
`AppWindow.Closing`, and hide them. Keep their form state and restore focus when
shown. Destroy them only on Quit. The tray icon belongs to an invisible native
top-level callback HWND on the same dispatcher. It is not a third product window
and not a message-only HWND, because Explorer restart broadcasts must reach it.
There is no WinForms loop or compatibility UI process.

The UI owner holds the tray, windows, dispatcher, preferences, timer, notification
manager, one existing NotificationBrokerClient and activation queue. Sync remains
in the separate enrolled-user agent process. Quit first rejects new work, removes
the icon, cancels/awaits broker and status work, unregisters notification handlers,
closes retained windows and exits XAML. It never stops the agent or changes startup.
Broker completion must not synchronously wait for the UI dispatcher. Existing
notification ACK must still mean accepted native delivery, not queued UI work.
Microsoft's [window management guidance](https://learn.microsoft.com/en-us/windows/apps/develop/ui/manage-app-windows)
supports native HWND/AppWindow handling; retention is our choice and needs the
probe's close/reopen evidence.

## Tray choice and cost

Choose direct `Shell_NotifyIcon`. Own a narrow bridge with NOTIFYICONDATA layout,
GUID identity, version-4 callback decoding, native popup menu, keyboard activation,
DPI-aware icon ownership, TaskbarCreated re-add/version reset and deterministic
NIM_DELETE/DestroyIcon/DestroyMenu/DestroyWindow. The UI worker owns this code
and its native checks. Use the existing branded icon with appropriate resolutions;
keep notification delivery on App SDK, not tray balloons. This adds no package or
third-party license. Its cost is maintaining interop correctness and desktop
regression evidence. [Microsoft's notification-area contract](https://learn.microsoft.com/en-us/windows/win32/shell/notification-area)
describes the callback HWND, icon identity and resolution requirements.

The tray GUID also includes the normalized actual executable path. The
AppInstance key remains stable across package versions, but unsigned root
apphosts installed under different MSIX version paths get different tray GUIDs.
Signing the MSIX does not Authenticode-sign the apphost. Microsoft's
[NOTIFYICONDATA troubleshooting](https://learn.microsoft.com/en-us/windows/win32/api/shellapi/ns-shellapi-notifyicondataw#troubleshooting)
ties a GUID to its executable path unless the executables qualify for its signing
exception. This choice can reset notification-area placement preferences after
an upgrade; it preserves the stable UI owner, enrollment and notification identity.
Native acceptance must launch version A, quit, upgrade to B and verify one working
tray icon and callbacks from B's different executable path.

The single library alternative considered is maintained
[H.NotifyIcon](https://github.com/HavenDV/H.NotifyIcon). Its
[MIT license](https://github.com/HavenDV/H.NotifyIcon/blob/master/LICENSE.md)
requires retaining its notice. Its current
[WinUI project](https://github.com/HavenDV/H.NotifyIcon/blob/master/src/libs/H.NotifyIcon.WinUI/H.NotifyIcon.WinUI.csproj)
targets .NET 10 and references WindowsAppSDK.WinUI 1.8.251105000,
DependencyPropertyGenerator 1.5.0 and its core project. It offers richer XAML tray
menus/tooltips without WinForms. That convenience adds wrapper/core dependency
updates, build generator review and compatibility resolution against our 2.5.1
SDK. Active source is evidence of maintenance, not proof of compatibility or a
support SLA. Two small windows and a fixed native menu do not justify those costs.
Do not add an extensible tray provider architecture. Revisit only if the direct
bridge fails a concrete keyboard, DPI or Explorer experiment that the library
resolves on the same supported OS matrix.

## Instance and activation ownership

Use AppInstance to register one installation/user owner and asynchronously redirect
secondary activations, rather than silently dropping them as the existing mutex
does. [Microsoft's instance guidance](https://learn.microsoft.com/en-us/windows/apps/develop/launch/multi-instance-apps)
explains the default multi-instance behavior and redirection API. A running
WinUI dispatcher must remain responsive during redirection. Subscribe activation
before exposing the owner key, queue arrivals until initialization finishes and
route them on the dispatcher. Register the owner before creating a tray, connecting
a broker or requesting an agent launch. Secondary processes do none of those.

Product key identity must include current-user SID and installation identity:
package family for MSIX, normalized executable/install identity for advanced
unpackaged installations. Package-version paths cannot define a packaged owner.
Recover retained roots through TrayActivationStore before device/broker resolution.
Explicit root changes cannot silently switch a live owner to another enrollment;
reject incompatible context with repair/relaunch guidance. Retain bounded,
validated IPC and current-user access. No localhost control server is introduced.
Use one idempotent session-start task per owner so simultaneous Start-menu,
startup, toast and tray actions cannot duplicate agent-launch requests.

Register NotificationInvoked, then AppNotificationManager, then obtain activation
arguments. Marshal both AppInstance and notification callbacks to the dispatcher.
Treat notification and AppInstance indications as navigation hints, not a second
sync/start command. Cold activation kind must be observed. The
[WinUI quickstart](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/app-notifications-quickstart)
and [packaged .NET setup](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/app-notifications-dotnet)
are the setup references. Keep the Stage 10 root executable, COM/toast identity
and manifest arguments. Secondary notification registration and owner exit races
must pass native checks. On redirect failure, report failure and permit a bounded
retry after owner exit; never silently declare delivery or create another icon.
The isolated probe deliberately exposes failure rather than implementing a new
product retry protocol.

The product serializes instance selection/redirection and complete shutdown with
an exclusive file handle in the current user's activation directory. Quit takes
this gate before disabling callbacks and retains it until notification cleanup
and owner-key removal finish. A relaunch waits asynchronously, then selects the
current owner again. The gate contains no data, retries for at most 20 seconds
and releases automatically after a process crash. This also prevents an exiting
owner from unregistering notifications after its replacement registers them.
Portable contention/release/timeout/cancellation tests exercise the gate;
AppInstance/dispatcher integration remains a native Windows check.

## Platform and deployment recommendation

Pin `Microsoft.WindowsAppSDK` **2.5.1**, matching the current tray. Microsoft's
[current stable downloads](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/downloads)
list 2.5.1 dated 2026-09-16; the linked
[stable release notes](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/release-notes/windows-app-sdk-2-0?pivots=stable)
confirm the version and XAML fixes. Use the [.NET SDK pin](../../../global.json),
Windows x64, `net10.0-windows10.0.19041.0`, and SupportedOSPlatformVersion
10.0.19041.0.
Recommend Windows SDK 10.0.26100.0 with matching Visual Studio WinUI C# XAML tools
for the native job. Native restore/build must confirm this combination before
migration acceptance; do not claim a successful toolchain from Linux. The
[Windows App SDK overview](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/)
retains Windows 10 support. Keep package MinVersion 10.0.19041.0 as well.
Avoid experimental sizing and newer-only backdrop APIs. Standard controls,
system resources and ordinary AppWindow sizing work as the fallback on Windows
10 and high contrast; no Mica requirement or support reduction is proposed.

Update, 2026-12-25: both windows now use the stable `MicaBackdrop` and `TitleBar`
controls. Mica is still not a requirement. Windows App SDK draws a solid background
by itself where Mica is unavailable, so there is no fallback code to maintain.

Keep full-trust MSIX, existing publisher/identity, root entry points and isolated
agent/UI/updater payloads. Continue self-contained App SDK deployment for the UI;
XAML/PRI/native runtime files belong in its isolated payload, not a flattened
merge with the agent runtime. Packaging and runtime deployment are separate,
as described by Microsoft's [packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)
and [deployment overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/deploy-overview).
A template-generated package must not replace Stage 10's pipeline. The packaging
worker owns resource layout, dependency inspection and unchanged manifest entry
points after the coordinator accepts this ADR. The UI worker owns app startup,
windows, dispatcher, tray and activation sequencing. They must not concurrently
edit startup or manifests.

The 2026-10-23 root-apphost investigation showed that physical isolation also
requires matching activation bindings and native dependency/resource loading.
Packaging relocates only the root executable's private activation-manifest DLL
bindings into `tray/` using SDK `mt.exe`; the nested manifest stays intact.
Before WinUI startup, `SetDefaultDllDirectories(DEFAULT_DIRS)` and
`AddDllDirectory` register the actual UI payload directory. An absolute-path
`LoadLibraryExW` preload of its MrtCore library uses `DLL_LOAD_DIR | DEFAULT_DIRS`.
Both OS handles remain for the UI process lifetime. This follows Microsoft's
[DLL search policy](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-setdefaultdlldirectories)
and [dependency-load flags](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryexw).
PATH, current directory and machine search settings stay unchanged. The
[Windows acceptance guide](../stage10a-windows.md) describes the runnable checks.
[Current status](../PROGRESS.md) records evidence and open checks separately from
this decision.

## Preserved behavior

Reuse TrayPairingOperation, TrayStartupPreference, NativePackageLifecycle,
TrayActivationStore, TrayPaths, AgentStatusReader, preferences and broker helpers.
The UI migration must preserve validation, HTTPS production, explicit Development
HTTP/bootstrap, approval on another device, cancellation, bounded waits and retry.
The visible pairing Start at sign-in checkbox defaults checked for fresh native
installs. Start session sync before applying startup preference. Read/change
failures preserve successful enrollment, keep pairing usable and give guidance.
Re-read startup after approval/change; Windows user/policy-disabled and
policy-enabled states lock controls and retain Windows authority. Advanced
installation controls and legacy migration guard remain. The
[StartupTask contract](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.startuptask?view=winrt-26100)
is the authority for those states.

Keep CurrentUser DPAPI, AppData/config/custom roots, bounded same-user broker,
grouping, deduplication, delivery ACKs, one catch-up summary and unresolved alerts.
The shared-change preference never suppresses conflicts/failures. Preserve
ADR-0011's increasing package versions, signing/trust separation, retained data,
external updater checkpoints and manual-repair limits. No file swaps, automatic
MSIX downgrade promise or fully logged-out sync support are introduced. The web
continues to own library/history/conflicts/device management.

## Probe and evidence boundary

[The runnable isolated probe](../../../tests/native-windows/winui-probe/README.md)
contains a real UseWinUI project, compiled App.xaml/ProbeWindow.xaml, two retained
instances, native tray bridge, AppInstance routing, synthetic current-user pipe,
notification registration and cleanup. Its unpackaged self-contained output
separates UI feasibility from packaging. It never enrolls or launches a real
agent, modifies startup, opens product pipes or accesses user skill folders.
Its system icon is deliberately synthetic. The run guide records limitations
including hidden-HWND versus taskbar-monitor DPI and cold-registration behavior.
Those must be resolved from observations, not inferred success.

All Microsoft/library sources above were consulted on 2026-10-20. Documentation
supports the proposal; it is not desktop evidence. On this Linux host only
source/static checks and the deliberate non-Windows build guard can run. Native
XAML build/publish, retained HWND behavior, keyboard menu, DPI/Explorer recovery,
warm/cold activation, single-instance races and cleanup remain unverified.
The later Windows worker must also prove unchanged full MSIX payload/COM/startup
identity, clean-VM dependencies, Windows 11 accessibility, retained roots across
update, product broker/DPAPI isolation, real separate-agent sync and installation/
repair/update/uninstall. Every unresolved Stage 06/07/08/09/10 and production gate
remains open. The coordinator owns progress/handoff updates and acceptance;
this bounded worker edits only this ADR and the new probe directory.
