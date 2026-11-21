# Implementation progress

Updated 2026-11-21. Stage 10 is merged in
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
| 11    | Planned; not started                                               | [Docker hosting plan](prompts/11-docker-hosting.md)         |
| 12    | Planned; not started                                               | [Release publishing plan](prompts/12-release-publishing.md) |

Current development commands and onboarding belong to the [development guide](../development.md).
Backup, restore, trust and release procedures belong to the [operations runbook](../../operations/runbook.md)
and [release checklist](../../operations/release-checklist.md).
Handoffs retain the decisions, base relationships, checks and limitations recorded at each stage.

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

A subsequent full independent review inspected all 54 changed files at
`cac67e93256d3add32504902d41a0e4a3847ff58`. Its tray GUID/path, help-startup and
sign-in acceptance findings are fixed in
`fd8e116b3dda31c6d66c50d891030c0f0db5f00a`. Two low-reasoning workers used disjoint
ownership; a fresh review confirmed the fixes. Coordinator acceptance passed
76 portable tray tests, 11 actual PowerShell checkpoint tests, script parsing,
formatting and diff checks. The handoff records exact scope and remaining native
tests. Windows acceptance remained unverified at that checkpoint.

The 2026-10-21 Windows evidence follow-up fixes product/probe analyzer failures,
the timezone-sensitive checkpoint assertion and raw ZIP-name validation. Native
publishing then exposed an omitted application PRI; both projects now publish
the generated index without weakening resource validation. Coordinator checks
on Windows 11 passed product Release build/publish, probe BuildOnly with MakePri,
all three product compiled XAML resources and package-root resource mirroring,
76 tray tests, 16 import tests, 11 actual Windows PowerShell 5.1 checkpoint tests
and eight package-policy tests. Lint, formatting and diff checks passed.
Substantive fixes and separate reviews used low-reasoning workers. The
[handoff](handoffs/10a.md#windows-evidence-fixes-2026-10-21) records the exact
starting head, commands and limits. Signed MSIX installation and real desktop
behavior remain unverified; the PR stays draft.

The 2026-10-23 native startup follow-up begins at exact PR head `d3b9581`, with
current base and merge-base `e89d8a4`. A controlled root launch reproduces the
activation failure. The fix aligns the root embedded manifest with the isolated
UI payload and configures native dependency/MrtCore loading before WinUI. The
complete unpackaged candidate reaches the actual pairing heading and Edit control
without PATH changes or diagnostic hooks. Pinned workspace build, lint, formatting,
API checks and all 85 tray tests pass. Five unchanged Windows systemd-test failures
also reproduce from the pristine starting source. The
[handoff](handoffs/10a.md#native-root-startup-fix-2026-10-23) records delegation,
native evidence and the signed installed-MSIX acceptance below. PR #24 remains
draft and existing desktop/production gates remain open.

Signed Windows 11 retesting from `937dd421848d557f91f00a312e823dc4b9b10358`
passed actual installed root WinUI/resources, ordinary/concurrent routing, genuine
warm/cold COM callbacks, synthetic installed-agent sync, manual Quit with continued
sync by the original agent, and version 7-to-8 retained-state replacement/uninstall.
The native COM trial also exposed and fixed Windows' `-Embedding` argument handling;
all 103 tray tests pass. Genuine sign-in/notification clicks and remaining
desktop/production gates stay unverified; Windows 10 is out of scope. Temporary machine trust was removed.
Automatic execution review blocked private signer/key cleanup; exact retained items
and manual cleanup commands remain in the local evidence folder. No blocked deletion
was retried. The handoff and PR comments record detailed results and limits.

The new top-level continuation from exact head `355c615` fixes all five remaining
Windows test failures in `21c203c`. Their fixture supplied a Unix-only fragment
path and failed ownership validation before reaching the escaping parser. Product
code is unchanged; the portable value-only test now checks both agent/updater
paths and additional malformed-escape rejection. Substantive implementation and
independent review used low-reasoning workers. Coordinator full `pnpm test` now
passes 500 runtime tests with 29 existing Windows skips, 103 tray tests and 136 web
tests. Restore/build/lint/format/API checks, package/import and actual PS5.1 helper
suites, fresh real WinUI publish and MakePri resource validation pass. The
[handoff](handoffs/10a.md#remaining-windows-test-correction-2026-10-23) records the
exact base, new evidence and scope. Installed GUI retesting requires new explicit
public-trust approval; no further desktop gate is closed. The old private signing
cleanup policy block remains unresolved and was not retried. PR #24 stayed draft at this checkpoint.

After exact new public-trust approval, installed Development `1.7.0.8` passed
unpaired address/HTTP validation, connection-error/retry handling, actual source
Production HTTP rejection, visible keyboard Tab/access-key checks and retained
single-owner relaunch. No enrollment or agent was run. The bounded guardians
uninstalled the package and removed machine trust before the 20-minute deadline;
Toolchains metadata is unchanged. These observations close only the stated
unpaired GUI checks. Full accessibility and remaining native/production gates
stay open. Automatic review blocked cleanup of two new nonsecret activation
files; they remain with guarded manual steps, in addition to the older private
signing cleanup limit. The handoff and new local GUI report retain exact results,
harness failures, cleanup recovery and restrictions. PR #24 remained draft at this checkpoint.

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
Three independent GPT-6.1-Sol xhigh review rounds resolved six accepted P2
findings. Those rounds finished at source head
`d4647174b23fb0dfa356814ca027e408a3eb65a8`; the handoff links each report and
records focused checks after the fixes. PR #23 targeted `main` directly.

Two later final-review P2 packaging regressions are fixed in
`d7f8170ee371c57a54ebb7ff785988584b64f3fd`, from exact reviewed PR head
`63b52a8aa9155663d41cd145121228ca47498b5e`. Full MSIX Development trust uses
`LocalMachine/TrustedPeople` with elevation and public-only certificate import.
Release preparation supplies native signing inputs and an explicit fixture
sequence; protected Production uses an external certificate. The handoff records
delegated ownership, 36 passing portable packaging/import/sequence tests,
workflow lint, PowerShell parsing/prerequisite probes, lint and formatting.
Native signing, installation and all existing platform gates remain unverified.

A focused pairing UX follow-up starts from
`02edcd05f2c3e307999abfb7a1615a8f3ea015e5` on the same PR and exact `main` base.
It adds a visible Start at sign-in choice to graphical first-run setup while
keeping successful pairing's current-session agent launch independent of startup
preference and Windows startup failures. Existing user and administrator startup
restrictions remain authoritative. Source commit
`7118ccee9c7364be6c6d86a06a1f66d6223bb681` passed all 47 portable tray tests,
the Windows cross-build with zero warnings/errors, lint and formatting. The
handoff records delegated ownership and native limitations; broader WinForms
redesign is separate. CI remains intentionally skipped.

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
`maintenance/root-companion`, directly from that exact `main` head, in
[PR #21](https://github.com/Wiktor102/skills-sync/pull/21) with no pending parent. The [maintenance handoff](handoffs/09-root-companion.md)
records explicit root opt-in, persisted lifecycle context, scoped update
recovery and local acceptance. Stage 10 was still planned at that checkpoint.
The earlier 2026-10-14 follow-up addressed six review findings in separate issue
commits, with 394 portable .NET tests and the complete installer suite passing.
Two additional partial-install findings are fixed in `7bb922a` and `75bed64`,
starting from exact reviewed head `bd720c4ec0d2b93866028cac68a309a5507a9526`.
Root foreground fallback now uses private installation units and preserves the
shared system-unit directory. Fresh unavailable-manager installs, including
pre-created empty application roots in user and root scopes, can retry in
foreground mode before any lifecycle context is written. Existing partial
installations retain service-verification requirements; nonempty unowned roots
remain protected. Coordinator acceptance passed the complete installer suite,
development guards, all 16 updater tests, lint, formatting, API drift and
shell/diff checks. Independent review found no remaining correctness findings.
CI is intentionally skipped for this maintenance PR at the owner's request;
local tests do not close native Linux or Windows acceptance gates.

## Automatic skill library improvement

A sharing-conversion correction in
[PR #27](https://github.com/Wiktor102/skills-sync/pull/27) starts directly from `main` at
`c5f5e5c57a18a0131d0ae64cda14f9d868b0eca0`. It removes stale personal inventory
reports for adopted folders, separates Create publication from local application,
and opens the shared detail after publication. The
[dedicated handoff](handoffs/09-sharing-conversion.md) records synthetic
share-action, replay, restart, conflict and continued-edit coverage, delegation,
coordinator acceptance and limits. This is independent of PR #15 and changes no
implementation stage state or native/production acceptance gate.

Merged in [PR #22](https://github.com/Wiktor102/skills-sync/pull/22)
on `feat/automatic-skill-sharing`, directly from
`1614d878decacaa1a98ea15fe59ad9beef75fe9b`, with no pending parent or stack.
The [dedicated handoff](handoffs/09-skill-library.md) records automatic personal
registration, one shared destination, durable local exceptions, explicit global
retention, migration, delegation and validation. This is a separate product
improvement. Windows Stage 10 was still planned at that checkpoint.

PR #22's six reviewed reliability fixes are implemented in `6c91512` and
validated locally. The follow-up started at exact reviewed head
`056a10933c72eb5cfc7f9f1d23039311276ffdd3` on the same base. They cover exclusive folder ownership and local privacy, reachable dirty
copies after deletion, structural personal edits, valid long filenames,
automatic process acceptance and portable recovery assertions. The dedicated
handoff records the final checks and unchanged platform gates.

Four additional PR #22 findings are fixed in `f708248` from exact reviewed head
`9cfe7846aaf79b9378e26ba44750f71d4bf5c8f4`, on the same implementation base.
Stopped canonical revisions remain stable during conflict resolution, untouched
sources stay usable after failed cross-filesystem deletion, surviving originals
remain reachable, and stopped local exceptions can be explicitly re-shared.
The complete local suite passed 477 runtime, 133 web and five portable tray tests;
real-process and browser acceptance also passed. The handoff records the precise
transfer rules, safe deletion refusal and Windows limitations. Stage 10 was still planned at that checkpoint.

## Dashboard UI polish

Existing [PR #15](https://github.com/Wiktor102/skills-sync/pull/15) is rebased
onto `main` at `e89d8a4ad8ec74965abbba508457e0248b614f1d` on 2026-10-25. It extends the
branding/control cleanup to automatic sharing, computer inventory, local skills,
menus and retention dialogs. The [polish handoff](handoffs/09-ui-polish.md)
records the exact branch relationship, delegation, local checks and refreshed
desktop/mobile evidence. The 2026-10-25 device-card follow-up adds flat metadata,
collapsed skills with counts and empty states, and a single header status with
hover/focus details. Luna xhigh and Sol low implemented disjoint parts; all 142
web tests, the web build, lint, changed-file formatting and real-server browser
checks passed. CI is intentionally skipped. Stage states and native acceptance
gates are unchanged.
