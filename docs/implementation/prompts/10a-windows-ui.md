# Stage 10A: modern Windows companion UI

Planned; not implemented. Runs after Stage 10 and before Stage 11. Later stages
keep their existing numbers.

Read ../SHARED-BRIEF.md, ../PROGRESS.md, ../REVIEW-CHECKLIST.md, ../versioning.md
and ../handoffs/10.md. Revisit [Stage 06](06-installation-notifications.md),
[Stage 10](10-windows-installation.md), ../stage06-windows.md, Windows
ADRs 0005, 0007, 0010 and 0011, and the native gates in handoffs 06 through 09.
Verify the merged Stage 10 head, including its visible pairing startup choice,
and inspect the current tray, lifecycle, notifications and packaging code.

## Outcome

Replace the WinForms pairing and status/preferences windows with a small native
Windows 11-style companion, using WinUI 3 unless the bounded investigation below
demonstrates a concrete blocker. Status/preferences existed before Stage 10;
Stage 10 adds graphical first-run pairing and native installation/lifecycle.
This stage deliberately changes the UI framework and presentation.

## Scope

- Keep two focused windows: first-run server address and pairing approval;
  local sync status and preferences. Use standard native controls, concise copy,
  system light/dark and high-contrast resources, accessible focus and restrained
  spacing. Avoid a navigation shell for two small windows.
- Preserve Open dashboard, status refresh, notification preference, startup
  controls and Start sync for this session. Show accurate pending, syncing,
  applied, offline, conflict, failure and notification-availability states with
  actionable errors. An unavailable server must not look like successful sync.
- The web dashboard continues to own skill library, editing, history, conflicts
  and device management. No desktop duplication, embedded browser/web runtime,
  extra pages or general UI/plugin architecture. Windows owns the MSIX install
  dialog; custom installer UI and a new package format are outside this stage.

## Decisions before migration

Consult current Microsoft primary documentation and record a short UI/lifetime
ADR with the chosen approach and a runnable Windows probe. The sources below
were checked on 2026-10-20; recheck them when implementing. Documentation is
design evidence, not a passed native experiment.

- Prefer one WinUI 3 UI host in `apps/tray-windows`. Reuse the existing pairing,
  lifecycle, status, preferences and broker helpers. Keep sync in the separate
  `apps/agent` process within the same installed package. Avoid retaining a
  WinForms message loop alongside XAML merely for its tray control. Any required
  compatibility host needs a concrete reason, ownership and removal boundary.
- WinUI has no first-party `NotifyIcon`. Compare a small Win32
  `Shell_NotifyIcon` bridge with at most one maintained WinUI-compatible library.
  Record maintenance/license/dependency costs and prove callbacks, context-menu
  keyboard access, DPI, Explorer restart and cleanup. Select one approach, not
  a tray abstraction framework. Microsoft documents the required HWND/callback
  and icon lifetime in [notification-area integration](https://learn.microsoft.com/en-us/windows/win32/shell/notification-area).
- Assign one UI process/lifetime owner for the tray icon, windows, dispatcher,
  broker and activation routing. Decide hidden-window retention versus window
  recreation explicitly. Closing either window must preserve the tray; Quit
  tray must dispose UI/notification resources while leaving the agent syncing.
  [AppWindow management](https://learn.microsoft.com/en-us/windows/apps/develop/ui/manage-app-windows)
  describes native window handling. Prove the selected lifetime on Windows.
- WinUI apps are multi-instance by default. Route Start-menu, startup, tray and
  warm/cold notification activation to the intended existing UI owner without
  duplicate icons, brokers or agent launches. Retain same-user isolation and
  explicit installation context. Follow [AppInstance guidance](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/applifecycle/applifecycle-instancing)
  without blocking the UI dispatcher or losing activation during startup/exit.
- Preserve Windows x64 and the Stage 10 Windows 10 build 19041 minimum in both
  project and package metadata. WinUI's Windows 11 appearance does not require
  dropping Windows 10. Pin a compatible stable App SDK/toolchain and guard newer
  visual APIs with working fallbacks. Microsoft documents [Windows 10 support](https://learn.microsoft.com/en-us/windows/apps/windows-app-sdk/).
  Any proposed support reduction needs an explicit decision and user approval.
- Keep Stage 10's full-trust MSIX identity, publisher, entry points and isolated
  agent/UI/updater payloads. Verify XAML resources and App SDK dependencies on a
  clean VM. Packaging and runtime deployment are separate choices in Microsoft's
  [packaging overview](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/packaging/)
  and [deployment guide](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/deploy-overview).
  Do not replace the existing package pipeline with a template's defaults.

## Behavior to preserve

- Keep server-address validation, dashboard approval from another device,
  bounded waits, cancellation and retry. Production uses HTTPS. HTTP requires
  the explicit Development choice and a Development bootstrap before credentials
  are sent. Never log pairing secrets, credentials or skill contents.
- Keep a visible Start at sign-in checkbox during pairing, checked by default
  for a fresh native installation. Respect `DisabledByUser`, `DisabledByPolicy`
  and `EnabledByPolicy`, reflecting the actual state with locked controls and
  Settings/admin guidance. Re-read state after approval and changes. Start the
  session agent independently of startup configuration; startup read/change
  failures must preserve successful enrollment and session sync. Keep pairing
  usable after startup inspection fails. Preserve the legacy-install guard and
  advanced-install controls. See Microsoft's [StartupTask contract](https://learn.microsoft.com/en-us/uwp/api/windows.applicationmodel.startuptask?view=winrt-26100).
- Preserve CurrentUser DPAPI and retained config/data/custom-root selection
  across argumentless launch, startup, notification activation and package
  updates. Malformed saved context must fail with repair guidance without
  overwriting enrollment. Retain same-user, unelevated IPC and existing bounded
  messages; no new unauthenticated localhost endpoint.
- Keep App SDK notifications, grouping/deduplication, delivery ACKs, one catch-up
  summary and unresolved alerts. The shared-change preference must not silence
  conflicts/failures; Windows notification settings still apply. Preserve the
  manifest COM/toast identity and root executable. Register the notification
  handler, then notification manager, before reading activation arguments;
  dispatch callbacks onto the UI thread. Test cold activation rather than
  assuming its activation kind. See [WinUI notification activation](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/app-notifications-quickstart)
  and [packaged .NET notification setup](https://learn.microsoft.com/en-us/windows/apps/develop/notifications/app-notifications/app-notifications-dotnet).
- Keep native package replacement, numeric version ordering, release-manifest
  verification, separate Development/Production signing and trust, retained
  AppData, update checkpoints and honest manual-repair limits from ADR-0011.
  Do not revive file swapping or promise automatic MSIX downgrade. Fully
  logged-out sync remains unsupported.

## Delegation

Use substantive `gpt-6.1-sol-low` workers with disjoint ownership or worktrees.
First assign the bounded WinUI/tray/lifetime probe and ADR. After the coordinator
accepts that decision, assign the two-window migration and Windows
packaging/activation acceptance to separate workers. Keep scope proportionate;
no simultaneous owners for app startup or package manifests. The coordinator
owns shared contracts/migrations unless explicitly assigned, reviews the entire
diff and runs final acceptance. No generated output is edited by hand.

## Acceptance

- Run `pnpm restore`, `pnpm build`, `pnpm test`, `pnpm lint`,
  `pnpm format:check`, `pnpm api:check` and relevant package tests. Keep portable
  tray-helper/sync tests runnable on Linux. Real WinUI/XAML compilation,
  resources, publish and MSIX signing/packing belong in Windows jobs, not the
  portable solution or Linux jobs. Do not bypass XAML compilation and call that
  a successful Windows build.
- On disposable Windows 11 and the retained Windows 10 baseline, inspect both
  windows in light, dark and high contrast. Record screenshots, keyboard-only
  pairing/tray actions, tab order, mnemonics, focus restoration, accessible names
  and Narrator output. Check text scaling, 100/150/200% DPI, mixed-DPI monitor
  moves and a small work area with long addresses/errors; controls must stay
  reachable without clipped guidance or a window opening off screen.
- Pair against a disposable server and verify real sync. Exercise invalid
  addresses, Production HTTP refusal, explicit Development HTTP, approval on
  another device, timeout/cancel/deny/expiry and retry without duplicate
  enrollment. Test the startup checkbox selected/cleared, user/policy states and
  startup read/enable/disable failure independently of successful session sync.
- Verify distinct UI/agent PIDs, window close/reopen, Quit tray with continuing
  sync, Start-menu relaunch, duplicate launches, sign-in/startup-disabled states,
  Explorer restart and session/logout limits. Test two Windows tray clients,
  grouped/replayed notifications, quiet settings, preference persistence,
  catch-up, warm/cold activation and custom roots across a versioned update.
  Verify CurrentUser credential access and second-user IPC rejection.
- On a clean disposable Windows VM, double-click install without PowerShell 7,
  then repeat install, repair, upgrade from Stage 10, locked/interrupted/failed
  update and uninstall. Verify trust rejection, dependencies and retained
  enrollment, pending edits, preferences, private/unmanaged files and custom
  roots. Use disposable signing inputs only; preserve the existing update
  failure/recovery reports and Linux onboarding.

## Finish

Open the stage PR, update ../PROGRESS.md and write ../handoffs/10a.md before
Stage 11. Record exact base/parent heads, ADR and tray dependency choice,
process/activation ownership, OS/SDK/package/signer versions, commands/results,
screenshots and remaining checks. Separate portable tests, Windows build/process
checks and actual desktop acceptance. Unavailable Windows checks stay unverified
and block claims of native acceptance; retain every unresolved Stage 06/07/08/10
and production gate. Use the repository's `[skip ci]` docs convention and keep
Husky enabled. Do not publish a release, alter trust on real systems, enroll real
devices or touch real skill folders without explicit authorization.
