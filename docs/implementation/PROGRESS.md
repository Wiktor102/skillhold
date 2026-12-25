# Implementation status

Reviewed 2026-12-25 against main at `f5e6d7e8cd1097ca667e95b81cb661808fa4346e`.
This describes implemented behavior and known evidence, not production readiness.

## What works today

- Stages 00 through 10A are merged. Stage 10A merged in [PR #24](https://github.com/Wiktor102/skills-sync/pull/24).
- One owner can set up the server, sign in, approve computers and revoke access.
  The server keeps revisions, history, conflicts and shared-skill authority.
- Companions discover personal skills, share chosen skills, keep computer-specific
  versions, queue offline edits and reconcile conflicts without discarding versions.
  The dashboard supports editing, imports, history, delivery and client updates.
- Linux has signed installation and an independent updater. Windows has native
  MSIX installation, WinUI pairing/status, sign-in startup and notifications.
  Windows sync runs in the user's session. Logged-out sync is unsupported.
- Portable tests and real-process fixtures cover sync, recovery, offline edits,
  updates and rollback. Browser checks cover desktop and narrow layouts.
  These checks do not prove native provider reload or operation on physical peers.
- Windows 11 acceptance at `c140929` proved warm/cold conflict-toast clicks,
  enabled/disabled sign-in startup, download-fault rejection and manual repair
  preserving enrollment and files. Earlier native runs proved installation,
  duplicate routing, COM activation, separate-agent sync and retained custom roots.
- [PR #98](https://github.com/Wiktor102/skills-sync/pull/98) records Linux process update/rollback and updater replacement passes.
  [PR #97](https://github.com/Wiktor102/skills-sync/pull/97) fixed stalled dashboard progress and update retries, closing issue #36.

## Still unproven

- Linux user systemd startup, logout, authorized lingering and recovery on a real
  host; explicit root-companion boot and service update recovery. Sources: 06,
  08, 09-root-companion and PR #98. Fixtures used mocked managers or processes.
- Clean Windows 11 installation without preinstalled App Runtime dependencies;
  native ACL, junction privileges, open-handle and sudden-power-loss behavior
  beyond portable fixtures. Sources: 02, 03, 04, 10 and 10A.
- Complete Windows light/dark/high-contrast, keyboard/focus, Narrator, text scaling,
  100/150/200% and mixed DPI, small work areas, long errors, Explorer restart,
  keyboard tray menu, shutdown races and resource cleanup. Source: 10A.
- Graphical pairing approval from another device, deny/expiry/cancel/retry,
  startup policy restrictions and startup API failures while session sync keeps
  working; native credential renewal and recovery. Sources: 10A and 10a-credential-renewal.
- Two Windows clients: notification grouping, ACK/replay/catch-up, quiet settings,
  preferences and current shared-skill names; second-user IPC rejection and
  explicit DPAPI isolation. Warm/cold activation alone does not close these.
  Sources: 06, 08 and 10A, including its notification-name follow-up.
- Native locked/interrupted update recovery and full retained-state checks.
  Carry a still-pending edit through update failure and repair, blocking only its
  upload while update claims proceed; confirm later sync without loss/duplication.
  Sources: 07, 08, 10 and 10A. Manual repair alone did not exercise this case.
- Installed Windows update status, crash restart and dashboard retry after a
  rejected update. Sources: PRs #97 and #100. Windows build/tests and synthetic
  window captures passed; the installed flows were not exercised.
- Protected production signing, trusted HTTPS release hosting and reverse proxies,
  encrypted backup/restore and a physical two-computer pilot with long-running
  credential renewal. Sources: 01, 06, 08, 09 and 10A.
- Live reload in authenticated coding-agent sessions. Applied means files reached
  disk. Sources: 04, 05, 09-sharing-conversion and 09-skill-library.
- Full browser accessibility/contrast audit and current hosted acceptance sequence
  beyond its recorded partial runs. Sources: ADR-0010 and 10A's CI follow-up.

Windows 10 and the removed PowerShell installer are outside these checks.
Disposable VM cleanup is historical test cleanup, not a release gate.

## What is next

- Fix known sync risks: [#103](https://github.com/Wiktor102/skills-sync/issues/103) and [#61](https://github.com/Wiktor102/skills-sync/issues/61) concern replacement-folder identity; [#104](https://github.com/Wiktor102/skills-sync/issues/104) concerns recovery blocking all skills.
  Other open follow-ups: [#62](https://github.com/Wiktor102/skills-sync/issues/62) lost upload confirmation, [#64](https://github.com/Wiktor102/skills-sync/issues/64) HTTP polling and [#65](https://github.com/Wiktor102/skills-sync/issues/65) editors replacing folders.
- Stage 11 Docker hosting is in open [PR #55](https://github.com/Wiktor102/skills-sync/pull/55).
  Its current branch still needs real companion sync through the documented proxy.
- Stage 12 release publishing has not started. No public image/release is claimed.
- Open [PR #47](https://github.com/Wiktor102/skills-sync/pull/47) changes local Windows package builds; native signing/install is unverified.
  Open PR #17 proposes CI runner migration.

Earlier handoffs and their numbered sources are in git history at `f5e6d7e8cd1097ca667e95b81cb661808fa4346e`, under `docs/implementation/handoffs/`.
