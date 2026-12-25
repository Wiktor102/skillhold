# Implementation status

Reviewed 2026-12-25 against main at `4baff75351666c5c8a4b03ff4164c5a334ee29c4`.
This page says what the code does and what has been checked. It does not claim production readiness.

## What works today

- One owner can set up the server, sign in, approve computers and revoke access.
  The server keeps revisions, history, conflicts and the list of shared skills.
- Companions find personal skills, share the ones you choose, keep computer-specific
  versions, queue offline edits and handle conflicts without discarding a version.
  The dashboard supports editing, imports, history, delivery and client updates.
- Linux has a signed installer and a separate updater. Windows has an MSIX package,
  pairing and status windows, startup at sign-in and notifications. Windows sync runs
  only while the user is signed in.
- Automated tests cover sync, recovery, offline edits, updates and rollback, partly with
  real server and companion processes. Browser checks cover desktop and narrow layouts.
- On a real Windows 11 computer: installation, opening conflicts from notifications,
  startup at sign-in switched on and off, a rejected download, and a manual repair that
  kept the enrollment and files. These ran at `c140929` or earlier.
- On Linux: process update, rollback and updater replacement ([PR #98](https://github.com/Wiktor102/skills-sync/pull/98)).

## Known gap

Shared skills are delivered only to `~/.agents/skills`. Claude Code reads
`~/.claude/skills`, so it does not see them unless each skill is linked there by hand.

## Not checked yet

**Linux**

- The systemd user service on a real host: startup, logout, lingering and recovery.
- The root companion after a reboot, and recovery of an interrupted service update.
  Earlier checks replaced systemd with a stand-in.

**Windows**

- A clean Windows 11 computer without the App Runtime already installed.
- File permissions, junction privileges, files held open by other programs and sudden
  power loss, beyond what the portable tests simulate.
- How the windows look and behave on a real desktop: high contrast, keyboard, Narrator, text
  size, display scaling, small screens, Explorer restarts and shutdown.
  [PR #105](https://github.com/Wiktor102/skills-sync/pull/105) redesigned them and lists what it did not check.
- With the installed app: approving, denying, expiring and retrying pairing from another
  device, startup blocked by policy, and renewing or recovering the credential.
- Two Windows computers: grouped, repeated and missed notifications, quiet settings,
  current skill names, and keeping a second Windows user out.
- With the installed app: a locked or interrupted update, update status, restart after a
  crash, and retrying a rejected update from the dashboard. Include an edit that is still
  waiting to upload, and confirm it syncs once afterwards.

**Everywhere**

- Production signing, trusted HTTPS downloads and a reverse proxy.
- Encrypted backup and restore.
- Daily use on two real computers, long enough for credentials to renew.
- Whether a running coding agent picks up a changed skill. "Applied" only means the
  files are on disk.
- A full accessibility and contrast check of the dashboard.

Windows 10 and the removed PowerShell installer are out of scope.

## What is next

- Sync risks: [#103](https://github.com/Wiktor102/skills-sync/issues/103) and [#61](https://github.com/Wiktor102/skills-sync/issues/61) are about telling a replaced folder from the
  installed one. [#104](https://github.com/Wiktor102/skills-sync/issues/104) is about one bad path stopping all syncing.
- Smaller follow-ups: [#62](https://github.com/Wiktor102/skills-sync/issues/62) lost upload confirmation, [#64](https://github.com/Wiktor102/skills-sync/issues/64) slow updates over plain
  HTTP and [#65](https://github.com/Wiktor102/skills-sync/issues/65) editors that replace whole folders.
- Docker hosting is in [PR #55](https://github.com/Wiktor102/skills-sync/pull/55). It still needs a real companion syncing through the
  documented proxy.
- Release publishing has not started. No image or release is public.
- [PR #47](https://github.com/Wiktor102/skills-sync/pull/47) changes local Windows package builds. Signing and installing its
  packages is unverified.

Earlier handoffs, with the evidence behind this list, are in git history at
`f5e6d7e8cd1097ca667e95b81cb661808fa4346e` under `docs/implementation/handoffs/`.
