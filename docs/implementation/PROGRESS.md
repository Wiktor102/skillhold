# Implementation progress

Updated 2026-12-01. Stage 10 is merged in
[PR #23](https://github.com/Wiktor102/skills-sync/pull/23) at
`f351bf5d8bbf2584ac3a4328f8aa114a994dc111`. Local acceptance and final
independent review passed on `a141f732c6cae804ccd9ea1d0e6d647d09ffdbbb`.
Stage 10A is merged in [PR #24](https://github.com/Wiktor102/skills-sync/pull/24)
at `06e6897e2bbb590c796c6d6f21bb29c2ead70cb1`.
Native desktop and production acceptance gates remain open.

| Stage | Current state                                                      | Historical evidence                                         |
| ----- | ------------------------------------------------------------------ | ----------------------------------------------------------- |
| 00    | Complete locally                                                   | [Handoff](handoffs/00.md)                                   |
| 01    | Complete locally                                                   | [Handoff](handoffs/01.md)                                   |
| 02    | Merged, PR #1                                                      | [Handoff](handoffs/02.md)                                   |
| 02B   | Merged, PR #2                                                      | [Handoff](handoffs/02b.md)                                  |
| 03    | Merged, PR #3                                                      | [Handoff](handoffs/03.md)                                   |
| 04    | Merged, PR #5                                                      | [Handoff](handoffs/04.md)                                   |
| 05    | Merged, PR #6                                                      | [Handoff](handoffs/05.md)                                   |
| 05B   | Merged, PR #7                                                      | [Handoff](handoffs/05B.md)                                  |
| 06    | Merged, PR #8; native gates remain                                 | [Handoff](handoffs/06.md)                                   |
| 07    | Merged, PR #9; native gates remain                                 | [Handoff](handoffs/07.md)                                   |
| 08    | Release candidate prepared; native and production gates remain     | [Handoff](handoffs/08.md)                                   |
| 09    | Merged, PR #16; native gates remain                                | [Handoff](handoffs/09.md)                                   |
| 10    | Merged, PR #23; native gates remain                                | [Handoff](handoffs/10.md)                                   |
| 10A   | Merged, PR #24; native gates remain; Win10 validation out of scope | [Handoff](handoffs/10a.md)                                  |
| 11    | Implemented; disposable Docker acceptance passed                   | [Handoff](handoffs/11.md)                                   |
| 12    | Planned; not started                                               | [Release publishing plan](prompts/12-release-publishing.md) |

Current development commands and onboarding belong to the [development guide](../development.md).
Backup, restore, trust and release procedures belong to the [operations runbook](../../operations/runbook.md)
and [release checklist](../../operations/release-checklist.md).
Handoffs retain the decisions, base relationships, checks and limitations recorded at each stage.

## Stage 11 Docker self-hosting

Stage 11 ships the non-root server image, Compose stack and HTTPS proxy. The
[hosting guide](../../operations/docker-hosting.md) covers owner setup, native
companion enrollment, stopped-volume backup, upgrade and historical restore.
Disposable Linux acceptance exercised real TLS pairing and synchronization,
restart and recreation, migration failure and recovery, and fresh enrollment
after historical restore. The [handoff](handoffs/11.md) records the exact base
and remaining production gates. Stage 12 owns publication.

## Node security maintenance

On 2026-10-23, maintenance from exact `main` base
`0341fd18515c1397ced2ed4832a246532844c37d` updates Node 24.18.0 to 26.12.1,
the newest official release at verification time, including the October 21
security fixes. pnpm remains 11.9.0. Release workflows use `.node-version`, and
pnpm settings move to the pnpm 11 workspace configuration so strict engine
checks take effect. The [maintenance handoff](handoffs/10-node-security.md)
records sources, delegation, validation and limits. This separate maintenance
changes no implementation stage state or native/production acceptance gate.

## Stage 10A modern Windows companion UI

[Stage 10A](prompts/10a-windows-ui.md) is implemented after Stage 10 native
installation and before Stage 11 Docker hosting. Stages 11 and 12 keep their
numbers. It migrates the two WinForms pairing and status/preferences windows
toward WinUI 3, preserving the separate sync agent, visible pairing startup
choice, Windows 11 target (Windows 10 out of scope), notifications and native update/trust rules.
The web dashboard retains skill management. The [stage handoff](handoffs/10a.md)
records the WinUI migration, direct Win32 tray decision, accurate sync status,
delegation and reviews. Local acceptance passed 534 runtime, 136 web and 70 tray
tests, build, lint, formatting, API/event checks and 41 packaging/development
fixtures. PR #24 targets the planning commit
`0341fd18515c1397ced2ed4832a246532844c37d` on `main` directly. Initial implementation
head was `22be3642f99f68638db4f24d6439d280e948603e`. GitHub Actions refused all jobs
before execution because account payments or spending limits require attention.
The PR stayed draft at that checkpoint until Windows XAML/publish/package/process checks ran. Native
desktop and production acceptance gates remain open.

A full review of all 54 files at `cac67e9` fixed three findings in `fd8e116`
(tray GUID derivation, help-before-startup ordering, sign-in reports); 76 tray
plus 11 PS5.1 checkpoint tests passed. The Oct 21 evidence follow-up fixed
analyzer failures, the checkpoint UTC assertion, ZIP validation and the missing
published PRI. The [handoff](handoffs/10a.md#windows-evidence-fixes-2026-10-21)
records heads, commands and limits; signed-MSIX and desktop acceptance stayed
open.

The Oct 23 native startup follow-up (from `d3b9581`, base `e89d8a4`) fixed the
installed-root `COMException` via manifest alignment plus restricted DLL search
and MrtCore preload; the unpackaged candidate reached real XAML controls. It
also fixed the cold-launch `-Embedding` parsing defect (103 tray tests). Signed
retesting from `937dd42` passed installed root/resources, routing, COM
callbacks, agent sync, Quit-with-continuing-sync and 7-to-8 replacement. The
[handoff](handoffs/10a.md#native-root-startup-fix-2026-10-23) records evidence
and limits; sign-in clicks and remaining gates stayed open, and the disposable
signer cleanup stayed policy-blocked.

The follow-up from `355c615` fixed all five remaining Windows test failures in
`21c203c` (Unix-separator fixture rejected by ownership validation; product code
unchanged): full `pnpm test` passes 500 runtime with 29 Windows skips, 103 tray
and 136 web tests, plus publish/MakePri validation. The
[handoff](handoffs/10a.md#remaining-windows-test-correction-2026-10-23) records
base, evidence and scope. Unpaired GUI checks on installed Development `1.7.0.8`
under bounded public trust passed (validation, HTTP refusal, keyboard, single-owner
relaunch; no enrollment). Accessibility and remaining gates stayed open; new
activation files and the old signing cleanup stayed policy-blocked.

The 2026-11-20/21 Windows 11 26H2 run (build 26300.9974; fixture baseline 1.7.0.65535, staged update 1.7.1.65535; source head `c140929`) verified a subset of desktop gates. Warm plus cold genuine conflict-toast clicks both bring Status forward (cold-click foreground fix `8a898e5` plus `c140929` refactor). A download fault reported `native-release-verification-failed` on the dashboard and local journal with the package staying at baseline; an induced post-deployment failure recorded `msix-repair-required`, and signed App Installer reinstall restored the same enrollment, preferences, targets and sentinel hashes with working sync. StartupTask enabled/disabled verified across real sign-outs/sign-ins with the preference restored to enabled. An offline edit synced (Pending to Succeeded) after the authority returned but before the updater ran. Full detail is in the git-ignored `.artifacts/windows-acceptance/pr24-c140929/results.md` and the PR #24 comments dated 2026-11-21, which already reflect this state. Still open: the [pending-edit follow-up](handoffs/10a.md#pending-edit-through-update-failure-follow-up), the dashboard repair-message defect ([issue #36](https://github.com/Wiktor102/skills-sync/issues/36)), VM cleanup (one disposable scheduled task may remain; final cert/task verification needs a private sign-in), and the broader Stage 10A gates in the [stage prompt](prompts/10a-windows-ui.md). The [handoff](handoffs/10a.md#windows-11-26h2-acceptance-2026-11-21) records the exact scope and limits.

Local checks re-run on `c140929` all pass with zero new decisions: `pnpm api:check`, `contracts:check`, `lint`, `format:web:check`, `format:dotnet:check`, `build:web`, `test:web` (30 files / 184 tests), `dotnet restore` plus `build` (0 warnings/errors, OpenAPI drift clean), `dotnet test` (532 total: 503 pass, 29 Unix-only skips, 0 fail), WinUI tray restore plus publish with real XAML/PRI, `format-hook` (8 pass / 2 conditional skips), `dev-packages` (6/6). Provenance: this machine carries .NET SDK 10.0.112 installed user-locally at `C:\Users\wikto\.dotnet` (not on PATH by default; prefix PATH with it for `dotnet` commands).

PR #24 merged into `main` at `06e6897e2bbb590c796c6d6f21bb29c2ead70cb1` on 2026-11-21. On the same day the owner decided Windows 10 is out of scope for Stage 10A validation (Microsoft has ended Windows 10 support); Windows 11 is the validation target, with no minimum-OS or installer change — project and package metadata stay as built. The [stage prompt](prompts/10a-windows-ui.md), [SHARED-BRIEF](SHARED-BRIEF.md), [REVIEW-CHECKLIST](REVIEW-CHECKLIST.md), [README](README.md), [LAUNCH-PROMPTS](LAUNCH-PROMPTS.md) and [stage acceptance](stage10a-windows.md) now target Windows 11 only. Dated "draft" language earlier in this section is historical; it describes the PR state at each checkpoint. The merge closes no native or release gate: the follow-ups above stay open into Stage 11.

The specification was drafted on `main` at
`08c1101f8a0e7bd4ead92dcbdb94406765ec948b`, using Stage 10 source/handoff at
`a141f732c6cae804ccd9ea1d0e6d647d09ffdbbb`, then reconciled directly on merged
`main` at `f351bf5d8bbf2584ac3a4328f8aa114a994dc111`. There is no pending
parent PR or stack. Full `pnpm format:check`, local Markdown links and
stage/dependency consistency passed. Microsoft sources are dated in the prompt.
No Windows execution or product validation was performed for this documentation
task. The Stage 10 handoff retains that stage's final review and merge evidence.

## Open acceptance gates

The local Hyper-V VM passed the synthetic desktop UIA smoke on 2026-10-24.
The [Windows acceptance skill](../../.agents/skills/windows-acceptance/SKILL.md)
has the smoke and recovery commands. The
[Stage 10A handoff](handoffs/10a.md#reusable-windows-acceptance-environment-2026-10-24)
records the checkpoint and evidence details.

The 2026-10-25 [native pairing attempt](handoffs/10a.md#pairing-acceptance-attempt-2026-10-25)
remains unverified. The harness stopped before submitting a pairing request.
Separate server probes verified Production HTTP refusal and pending-credential
expiry. Pairing, enrollment, startup policy and session-sync acceptance remain open.

Clean-VM Windows installation, remaining Task Scheduler, tray notifications, session/logout and
locked-file updates remain unverified on a real Windows desktop. Real Linux
user-systemd logout/lingering and root system-service boot/recovery, a second physical computer, production signing and
HTTPS inputs, encrypted backup/restore and a physical-device pilot remain gates.
Portable checks and historical CI results do not close native acceptance.
No production readiness, public release or real-device deployment is claimed.

## Stage 10 native Windows installation

The native Windows path uses per-user full-trust MSIX, graphical first-run
pairing, user-controlled startup and a separate background agent. Production
updates use Windows package deployment with pinned release-manifest verification,
durable checkpoints and explicit manual-repair reporting when health fails.
Development packages use separate signing and an increasing numeric sequence.
Devices provides native downloads while Linux retains shell onboarding.
The [stage handoff](handoffs/10.md) records the exact base, delegated ownership,
version/trust decisions and local checks. CI is intentionally skipped. Real
Windows SDK, installation, desktop, lifecycle and update checks remain open.
Three xhigh review rounds resolved six accepted P2 findings (head
`d4647174b23fb0dfa356814ca027e408a3eb65a8`); two later P2 packaging regressions
fixed in `d7f8170` with 36 packaging/import/sequence tests passing. Full MSIX
Development trust uses `LocalMachine/TrustedPeople`; Production uses an external
certificate. A pairing UX follow-up added the visible Start at sign-in choice
(`7118ccee`, 47 tray tests, clean cross-build). The [stage handoff](handoffs/10.md)
records ownership, trust decisions and checks; native gates stayed open and CI
was intentionally skipped.

The [final independent review](https://github.com/Wiktor102/skills-sync/pull/23#pullrequestreview-5584048978)
passed on exact head `a141f732c6cae804ccd9ea1d0e6d647d09ffdbbb`, with complete
runtime, tray, web and packaging checks recorded in the handoff. PR #23 merged
at `f351bf5d8bbf2584ac3a4328f8aa114a994dc111` on 2026-10-20 at 10:53:31 UTC.
CI was intentionally skipped, including the merge commit. No native, release or
production gate was closed. Stage 10A follows before Stage 11 Docker hosting.

## Maintenance after Stage 09

Cleanup PR #18 is merged into `main` at
`369f9b048888ba78481b746c68820f48524604f3`, including the safety parent
`60370cba881bbd961daa783bf43227b1bd14fe69`. The historical
[recovery handoff](handoffs/09-safety.md) and
[cleanup handoff](handoffs/09-maintenance.md) retain the original branch bases.

Root-owned Linux companion maintenance is implemented on
`maintenance/root-companion` in
[PR #21](https://github.com/Wiktor102/skills-sync/pull/21) with no pending parent. The [maintenance handoff](handoffs/09-root-companion.md)
records explicit root opt-in, lifecycle context, scoped update recovery and
local acceptance (394 .NET tests, full installer suite, 16 updater tests, plus
`7bb922a`/`75bed64` partial-install fixes). CI intentionally skipped; native
gates unchanged.

## Automatic skill library improvement

A sharing-conversion correction in
[PR #27](https://github.com/Wiktor102/skills-sync/pull/27) removes stale personal inventory
reports, separates Create publication from local application and opens the shared
detail after publication. The
[dedicated handoff](handoffs/09-sharing-conversion.md) records coverage, delegation,
acceptance and limits; no stage state or gate changes.

Merged in [PR #22](https://github.com/Wiktor102/skills-sync/pull/22):
automatic personal registration, one shared destination, durable local exceptions
and explicit global retention. The [dedicated handoff](handoffs/09-skill-library.md)
records migration, delegation and validation. Six reliability fixes in `6c91512`
plus four follow-ups in `f708248` (conflict stability, safe deletion refusal,
transfer rules) passed 477 runtime, 133 web and five tray tests with
real-process and browser acceptance. Separate product improvement; no stage
state changes.

## Dashboard UI polish

Existing [PR #15](https://github.com/Wiktor102/skills-sync/pull/15) extends the
branding/control cleanup to sharing, inventory, local skills, menus and retention
dialogs, plus a device-card follow-up (flat metadata, collapsed skills, header
status). The [polish handoff](handoffs/09-ui-polish.md) records branch, delegation,
checks and evidence; all 142 web tests, the build, lint and browser checks passed.
CI intentionally skipped; states and gates unchanged.
