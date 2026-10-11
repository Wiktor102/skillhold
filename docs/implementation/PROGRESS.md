# Implementation progress

Updated 2026-10-11.

| Stage | Status                                                      | Branch or PR                                                                                                                                                          | Evidence                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                                      |
| ----- | ----------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------- | --------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| 00    | Complete locally                                            | Foundation commit `91c49a3` on `stage/00-foundation`; no remote is configured                                                                                         | Linux restore, format, lint, build, tests, contract drift checks, and browser verification passed                                                                                                                                                                                                                                                                                                                                                                                                                                             |
| 01    | Complete locally                                            | Implementation commit `c5552f9` on `stage/01-server-auth`; no remote is configured                                                                                    | Linux restore, format, lint, build, 7 web tests, 13 .NET tests, contract checks and API drift checks passed                                                                                                                                                                                                                                                                                                                                                                                                                                   |
| 02    | Complete and merged                                         | PR [#1](https://github.com/Wiktor102/skills-sync/pull/1), merge commit `6cc4e05`, implementation `77d6bd1`, review fixes through `3404684`                            | Linux format, lint, build, 7 web tests, 99 .NET tests, contract checks and API drift checks passed; all 8 Linux and Windows CI jobs passed on `3404684` and its handoff commit                                                                                                                                                                                                                                                                                                                                                                |
| 02B   | Complete and merged                                         | PR [#2](https://github.com/Wiktor102/skills-sync/pull/2), implementation `9235871`                                                                                    | Linux restore, format, lint, build, 7 web tests, 101 .NET tests, contract and API drift checks passed; desktop and mobile browser verification passed                                                                                                                                                                                                                                                                                                                                                                                         |
| 03    | Complete and merged                                         | PR [#3](https://github.com/Wiktor102/skills-sync/pull/3), implementation `1faaf0a`, review fixes through `f7ea1db`                                                    | Linux build, format, lint, 7 web tests, 137 .NET tests, contract and API drift checks passed; three follow-up regressions fixed and all five review threads resolved                                                                                                                                                                                                                                                                                                                                                                          |
| 04    | Complete and merged                                         | PR [#5](https://github.com/Wiktor102/skills-sync/pull/5), merge commit `55227f1`, PR head `e220cba`, based on Stage 03 merge `0a5ae0c`                                | Linux build, format, lint, 7 web and 225 .NET tests, 26 focused deployment regressions, event contracts and API drift checks passed; all 8 Linux and Windows CI jobs passed on the final PR head                                                                                                                                                                                                                                                                                                                                              |
| 05    | Complete and merged                                         | PR [#6](https://github.com/Wiktor102/skills-sync/pull/6), implementation `e9091b0`, based on `b14ec10`                                                                | 31 web and 236 .NET tests, build/format/lint/contracts/API drift, real server/two clients, browser workflows and inspected screenshots passed; remote CI pending; see [handoff](handoffs/05.md)                                                                                                                                                                                                                                                                                                                                               |
| 05B   | Complete and merged                                         | PR [#7](https://github.com/Wiktor102/skills-sync/pull/7), merge `e8ba6be`, based on Stage 05 merge `b0ff72f`                                                          | Web-only redesign; 78 web tests, tsc, lint, format, vite build and preview smoke check passed; .NET suite not runnable in this container (no SDK; no .NET changes); see [handoff](handoffs/05B.md)                                                                                                                                                                                                                                                                                                                                            |
| 06    | Complete and merged                                         | PR [#8](https://github.com/Wiktor102/skills-sync/pull/8), merge `5f19012`, final implementation `018c57e`, base `e8ba6be`                                             | Final 288 .NET and 82 web tests passed; both installer suites, package tests, build/lint/format/contracts/API drift passed; native Windows package/task CI passed; real systemd/Windows desktop checks remain unverified; see [handoff](handoffs/06.md)                                                                                                                                                                                                                                                                                       |
| 07    | Complete and merged; native lifecycle validation unverified | PR [#9](https://github.com/Wiktor102/skills-sync/pull/9), merge `1a0abd2`, implementation `d7af257`, final installer fix `34409b5`, based on Stage 06 merge `5f19012` | Review fixes capture the rollback version on first claim, reject hyphenated prerelease downgrades and preserve updater recovery during uninstall. Final review passed 89 web and 323 .NET tests; installer fixes `aa97d1e`/`34409b5` passed Linux/PowerShell regressions, package, format, API and contract checks. Stage acceptance includes real Linux update/rollback/interruption, signed packages/installers and desktop/mobile browser checks; final installer-fix CI result not recorded in the handoff; see [handoff](handoffs/07.md) |
| 08    | Release candidate prepared; native gates unresolved         | PR [#11](https://github.com/Wiktor102/skills-sync/pull/11), implementation `dc63591`, exact base `10088173fe849239de0515d26b6fe6de15fccf7a`                           | Reviewed offline backup/restore and Linux two-client/browser/signed-package acceptance; 90 web and 325 .NET tests passed. Windows process/native package/task CI passed on `1c9b4cb`; Linux backup follow-up CI and real Windows desktop/Linux systemd acceptance remain gates; see the [handoff](handoffs/08.md).                                                                                                                                                                                                                            |
| 09    | Complete locally; native gates remain                       | PR [#16](https://github.com/Wiktor102/skills-sync/pull/16), implementation `1d0357a`, predecessor `d5f2371`                                                           | Portable build, 106 web and 348 .NET tests, lint/format/API/contracts, signed development downloads, real LAN two-client sync/offline refresh/reconnect and browser acceptance passed; native Windows/user-systemd/physical-machine gates remain                                                                                                                                                                                                                                                                                              |
| 10    | Planned; not started                                        | No implementation branch or PR assigned                                                                                                                               | [Native Windows installation plan](prompts/10-windows-installation.md); depends on 09; MSIX-first investigation with evidence-driven MSI fallback                                                                                                                                                                                                                                                                                                                                                                                             |
| 11    | Planned; not started                                        | No implementation branch or PR assigned                                                                                                                               | [Docker self-hosting plan](prompts/11-docker-hosting.md); depends on 10; API/dashboard container only, native companions                                                                                                                                                                                                                                                                                                                                                                                                                      |
| 12    | Planned; not started                                        | No implementation branch or PR assigned                                                                                                                               | [Public release publishing plan](prompts/12-release-publishing.md); depends on 11; GitHub assets and GHCR image through cross-platform CI                                                                                                                                                                                                                                                                                                                                                                                                     |

## Planned continuation after Stage 08

Stages 09 through 12 are agreed plans, saved on 2026-10-11. Each is a separate
sequential implementation stage and PR. The order is development onboarding,
native Windows installation, Docker hosting, then public release publishing so
release tooling can consume both the final Windows package format and server
image. The shared convention is recorded in [versioning.md](versioning.md).

No implementation or acceptance is claimed for these stages. Write their
handoffs only when actual work is performed. Existing Stage 08 native lifecycle,
notification/update and production-input gates remain unresolved; extending the
roadmap does not close them. Verify actual predecessor commits and intervening
fixes before creating the next stage branch.

## Formatting prerequisite before Stage 08

PR [#10](https://github.com/Wiktor102/skills-sync/pull/10) on
`chore/format-on-commit` imports the JS/React and C# formatting
conventions from `Wiktor102/oko-szefa`, formats the existing repository and installs
an obligatory staged-file hook through `pnpm install` and `pnpm restore`. CI checks
the same rules and exercises the hook on Linux and Windows. The
[formatting handoff](handoffs/07F.md) records the exact Stage 07 base, source rules,
delegation, validation and platform limits. PR #10 merged at `10088173fe849239de0515d26b6fe6de15fccf7a`. Stage 08 is in progress on `stage/08-release-acceptance`, based on that merge.

## Stage 00 result

The repository now has a pinned pnpm and .NET 10 workspace, portable server and agent processes, shared sync contracts, reproducible OpenAPI-to-TypeScript generation, event-schema validation, a restrained React shell, architecture records, and Linux/Windows CI definitions.

The original supplied pack remains at `docs/skills-sync-implementation/` and is ignored by Git. Its canonical files were copied into `docs/implementation/`; the generated `ALL-PROMPTS.md` duplicate and archives were excluded.

Linux validation passed with Node 24.18.0, pnpm 11.9.0, and .NET SDK 10.0.112. The Windows portable workflow is defined but has not run because this repository has no remote. The Windows tray project is intentionally absent and stays isolated from portable builds.

Stage 01 prerequisites are the contracts in `packages/contracts`, the API client in `packages/api-client`, and the ADRs in `docs/implementation/adr`. Branch from the current `stage/00-foundation` head, which contains foundation commit `91c49a3` plus its handoff metadata update.

## Stage 01 result

The server now persists its owner account, browser sessions, throttles, pairings, device credentials and bounded audit history in a versioned SQLite schema. Initial setup requires a configured high-entropy bootstrap secret. Browser access uses PBKDF2 password hashing, expiring `HttpOnly` cookies and session-bound CSRF tokens. Production rejects direct HTTP after trusted proxy processing.

Device enrollment uses a short display code plus a separate one-use random secret. Approval, denial, claim, protocol negotiation, device-scoped heartbeat, credential rotation and revocation run against real SQLite state. Device bearer verifiers are hashed. Revocation invalidates active SignalR access, and SignalR messages remain reconciliation prompts rather than durable acknowledgements.

The web shell has real setup, login, logout and device approval screens. Generated OpenAPI types remain the web contract source. Skill synchronization is still absent by design.

Stage 01 was reviewed by a separate Luna-max worker after integration. The review found and drove fixes for blank bootstrap setup, production HTTP handling, oversized login inputs, terminal pairing retention, SignalR revoke races and migration file permissions. T3 browser automation was unavailable, so visual browser inspection remains unverified. No remote exists, so the required PR could not be opened.

## Stage 02 result

The server now owns an authenticated canonical skill library with stable skill IDs, immutable complete-folder revisions, tombstones, history, restore, safe folder and ZIP import, ZIP export, conflict preservation and a durable change cursor. All mutations use operation IDs and expected base revisions. Duplicate requests replay their recorded result, while stale writes keep the incoming snapshot in an open conflict.

Revision bytes live in an owner-only file store coordinated with SQLite by durable journals. Startup recovery completes or acknowledges interrupted operations. Deterministic skill and revision IDs make a request retry safe even when the process stopped after file publication but before the database commit.

The editable canonical directory is a derived projection. Its watcher uses stable full scans at startup, after file-system hints and periodically. Invalid scans preserve the last published state. Expected hashes prevent self-write loops, persistent identity records survive folder renames, and failed or conflicting publications remain eligible for the next reconciliation.

The portable format rejects traversal, symlinks, unsafe Windows names, case or Unicode collisions and configured size limits before publication. Raw bytes and supported executable metadata round-trip without executing imported content. The generated OpenAPI client includes the owner library API and device-scoped change cursor. Cross-machine transfer remains Stage 03 work.

PR review follow-up preserves unscanned projected edits during delete as incoming conflicts and quarantined raw bytes, reconciles offline folder deletion and rename before startup projection repair, and keys watcher operations by canonical base revision so repeated content cycles publish. It also closes migration backup connections before retention cleanup on Windows. The follow-up Linux suite passed with 85 .NET tests, and all 8 Linux and Windows CI jobs passed on `8f2b176`.

A second review follow-up uses each watcher's captured base revision for edits and deletes, so a concurrent owner revision produces a preserved conflict. It gives a new folder at a reused path a distinct creation operation after the previous skill moves away. The watcher now records projected revision IDs only after a successful projection. The Linux suite passed with 93 .NET tests, and all eight Linux and Windows CI jobs passed on `d6635d6`.

A third review follow-up handles edits made after an owner projection but before the watcher scans it. The watcher bases those edits on the latest successfully applied projection, including edits that restore old content. Owner projections and deletion repair now serialize, and delayed stale projections check the active canonical revision before writing. The Linux suite passed with 98 .NET tests, and all eight Linux and Windows CI jobs passed on `09dde2a`.

A final review follow-up retains folders displaced by owner projections in an owner-only sibling quarantine. A Linux editor can write through an open handle after the last hash check; the retained folder keeps those bytes reachable. The focused regression writes after the update response and finds the edit in quarantine. The Linux suite passed with 99 .NET tests. Quarantine requires backup coverage and manual inspection before cleanup.

## Stage 02B result

The product and runtime now identify as Skillhold. The .NET solution, projects, assemblies and namespaces use `Skillhold.*`; pnpm packages use `@skillhold/*`; the public headers, cookies, authentication identities, generated OpenAPI document, event schema IDs, CLI output and browser copy use the settled name. The shell retains its established layout and adds a small accessible Skillhold mark.

Existing Stage 02 databases open without a schema rewrite because no persisted product-name field existed. Accounts, sessions, device credentials, stable library IDs, replay records, conflicts, tombstones and cursors remain intact. Old session cookies work until their stored expiry. The revision store reads legacy manifests and interrupted stages without changing immutable bytes, while new snapshots and temporary writes use Skillhold markers.

The compatibility suite creates a Stage 02-shaped database and file store, starts Skillhold against it, verifies authority and library state, retries an old operation exactly, restarts, and resumes an interrupted legacy publication. Linux validation passed with 7 web and 101 .NET tests. T3 browser checks covered setup and the authenticated shell at desktop and mobile widths. Windows CI and native behavior remain pending on the stage PR.

## Stage 03 result

The portable Skillhold background service now pairs, runs in the foreground, reports status and diagnostics, and synchronizes complete shared skill folders through authenticated HTTP. SignalR prompts wake reconciliation, but the durable server cursor controls correctness. The CLI supports isolated config and data roots plus a one-cycle process-test mode.

Local SQLite state separates immutable queued bytes from mutable working folders. It tracks per-skill bases and applied revisions, operation results, retries, conflicts, tombstones, processed events and the durable cursor. Complete local snapshots and working-tree application use recovery journals. Startup scans preserve offline edits before downloads, and periodic full scans cover watcher loss.

Server device routes accept stable skill IDs, bounded complete snapshots and idempotent operations. Per-device acknowledgements record applied, conflict and failed state. Simultaneous edits, rename-versus-edit and delete-versus-edit preserve the losing content as a conflict. A Linux process harness starts a real server and two foreground background-service processes, verifies byte-identical transfer and restarts a client from durable state.

Stage 04 can build target-agent discovery and owned deployment on top of the shared cache and observed local revisions. It must keep local-only content outside the shared library and add OS lifecycle adapters without moving synchronization logic out of the portable core.

## Stage 04 result

The background service now discovers personal targets, applies owned links or copies and reports each target's actual revision. Server selections survive restarts and distinguish pending, offline, conflict, failed, applied and disabled state. Shared discovery paths and preserved unmanaged originals report an explicit coupling constraint.

Copied shared edits enter the durable outbox against their deployed base; stale competing edits remain conflicts. Deployment journals recover interrupted installation, disable and rename, while sibling quarantines preserve displaced and late-edited copies. A matching conflict resolution may replace only the exact recorded conflict bytes.

Local-only inventory and content live separately on the owning device. Import preserves originals, edits check local revisions, and explicit promotion creates a new shared identity. Bounded online relay requests do not retain local contents in server storage or expose them to another device. Generated HTTP and event contracts are ready for the Stage 05 dashboard.

PR review fixes preserve conflict resolutions received before copied-upload retries, allow exact successfully published copies to receive newer canonical content, and deploy imported copies separately from colliding originals using portable collision rules. Verified target-root changes now create a new deployment operation without changing the selection. Linux acceptance passed with 7 web and 225 .NET tests, including 26 independently run focused deployment regressions. The [adapter matrix](adapter-capabilities.md) and [Stage 04 handoff](handoffs/04.md) record discovery sources, operational constraints and native-platform limits.

## Stage 05 result

The dashboard now covers shared creation/import, complete-folder text and binary editing, drafts, preview, history, restore, deletion, conflict resolution, target selection, machine-local editing/promotion, activity and settings through real APIs. Owner SignalR prompts refresh query caches; expired sessions and remote revisions preserve dirty editors. Stable session CSRF supports concurrent tabs. Agent heartbeat and empty-file restart regressions found by the real workflow were fixed.

Linux acceptance used an isolated server and two foreground clients, with byte-identical deployment, explicit local promotion, copied conflicts, disconnect/reconnect and revocation. T3 and headless Playwright screenshots were inspected at desktop and narrow widths. The [Stage 05 handoff](handoffs/05.md) records the exact Stage 04 base, delegated ownership, checks and native-platform limits. Stage 06 owns installation and OS lifecycle; Stage 07 owns update controls.

## Stage 06 result

Signed self-contained package generation, HTTPS installers, per-user lifecycle helpers and the Windows WinForms/App SDK tray are implemented. The durable metadata notification journal supports replay deduplication, bounded catch-up summaries, failures/conflicts and offered-sequence acknowledgements over current-user named pipes. Tray status polling is read-only and does not keep a stopped agent online. The dashboard shows signed-host install/pair commands within the Stage 05B design.

Acceptance used disposable signed Linux packages, a real packaged server/client, pairing, SIGTERM/restart, repeat install, repair and uninstall preservation. PowerShell trust and archive tests ran on Linux; native Windows package/Task Scheduler checks have their own workflow. Real user systemd/lingering and interactive Windows toast/session behavior remain unverified. Production signing/hosting are operator prerequisites. Updates and rollback remain Stage 07 work.

PR #8 code-quality follow-up removes redundant tray cursor persistence, unused
settings/API and duplicate shutdown/retry handling. Preference storage, device
parsing and status reading have separate responsibilities. Linux release
fingerprinting is shared by install, repair and uninstall, with standalone
bootstrap coverage. Production pipe stream restrictions now have regression
checks. The Stage 06 handoff records validation and native-platform limits.

## Stage 07 result

The owner can queue trusted releases for selected compatible computers from the
Devices page and cancel before claim. Offline computers wait honestly. Own-device
commands and immutable ordered checkpoints preserve job identity across retries,
lost responses and reconnects. The independent helper verifies and stages signed
versioned binaries, quiesces the owned lifecycle, checks actual local process
health and restores the previous version after a failed start.

Real Linux process acceptance preserved enrollment, local-only files and a
durable offline edit through replacement and reconnection. It also covered
failed health, executable-start errors, interrupted restart/rollback, tampered
artifacts, incompatible state metadata, truncated downloads and cancellation.
Signed self-contained package/install checks and real desktop/mobile browser
queue-and-cancel checks passed. The [handoff](handoffs/07.md) records exact base,
delegation, state transitions and trust policy. Real user-systemd recovery,
Windows replacement/locked-file/session behavior and production key/origin setup
remain prerequisites for a real rollout. Stage 08 owns integrated acceptance
and release-candidate operations; the product is not marked production-ready.

## Stage 08 result

The release candidate adds repeatable real server/two-client, fresh-server restore
and actual dashboard browser acceptance. Offline backup bundles cover SQLite,
revision files, canonical projections and retained sibling roots; historical
restore requires protected startup and fresh client re-enrollment with pending
edits exported first. Corrupt snapshot journals cannot direct cleanup at foreign
folders. Reauthentication preserves keyboard focus and drafts, and editor syntax
and selections remain readable across light/dark mode changes.

The [operations runbook](../../operations/runbook.md),
[release checklist](../../operations/release-checklist.md) and
[handoff](handoffs/08.md) record commands, evidence, trust and restore policy.
Disposable signed Linux packages and real update/rollback processes passed.
Windows process/native package/task CI passed. A protected same-user process
caused Linux backup CI to fail; the follow-up preserves readable-storage refusal
while warning about inaccessible descriptors. All 11 backup tests and fresh-server
restore passed under an unprivileged user with that protected process active.
Follow-up CI, production signing/HTTPS inputs, real Windows desktop notifications/
session/locked-file updates and Linux user-systemd/lingering remain unresolved gates. No release, deployment or real-device enrollment was
performed; the product is not marked production-ready.

## Setup validation feedback follow-up

Branch `fix/setup-validation-feedback` targets `main` from exact base
`1d77f7af62ba9bdbe29310736ca342e6b8a409fc`. Setup now explains the password minimum
and shows accessible field errors for local validation and server rejections.
All 100 web tests, 13 authority integration tests, web build, lint, API drift and
real-server desktop/narrow Chromium setup checks passed. The
[handoff](handoffs/08.md) records delegation, behavior and browser-tool limits.

## Stage 09 result

`pnpm dev` prepares local signed host companions, starts the LAN-facing dashboard
and reuses validated downloads. `pnpm dev:packages` refreshes stale source inputs;
commit, dirty status and package-input hashes preserve actual download identity.
Devices provides explicit development trust/HTTP installation and owner-approved
pairing, with a server-driven DEV pill. Bounded Development-only downloads exclude
private state. Manual development refresh preserves enrollment and pending edits,
with coherent release/updater rollback after late registration failure.

The [development guide](../../development.md) and [handoff](handoffs/09.md) record
commands, delegated ownership, exact base, trust decisions, Linux process/browser
evidence and native-platform limits. Production publishing, hosting and rollout
remain later work. Native Windows lifecycle, real user-systemd logout/lingering
and a second physical computer remain unverified.

PR #16's simplification follow-up reuses the shared release signer/verifier,
collects final asset hashes once and removes unused build metadata. Unchanged
Windows development reinstalls keep the running client when the verified package,
stable updater and configuration match. Changed installs retain lock and rollback
protection. The [handoff](handoffs/09.md) records follow-up validation and limits.
