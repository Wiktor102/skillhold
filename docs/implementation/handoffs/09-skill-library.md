# Automatic skill library and synchronization

Date: 2026-10-15. This product improvement is separate from Windows Stage 10.

## Base and scope

Branch `feat/automatic-skill-sharing` uses the app-owned worktree
`/var/lib/t3code/worktrees/skills-sync/feat-automatic-skill-sharing`. It starts
from exact clean `main` commit `1614d878decacaa1a98ea15fe59ad9beef75fe9b`, the
merge of PR #21. The initial local HEAD, remote main and merge base all matched
that commit. There is no pending parent or stack. No unrelated changes were
present when work began. The repository remains `/root/skills-sync`.

The agreed product decisions replace Stage 04/05's manual personal import,
copy-on-promotion and per-target selection workflow. Historical handoffs remain
unchanged. Living deployment, discovery, stage and development guidance now
specifies the automatic workflow. Stage 10 remains planned and unstarted.

## Resulting behavior

Pairing registers discovered personal identities as metadata without changing,
copying or uploading their files. Private read/edit requires the owning online
companion. Metadata remains available offline. Personal saves operate at the
original safe location, preserve complete bytes and supporting files, and keep
old and proposed snapshots plus recovery metadata on that computer only.
Interrupted saves and deletions recover without requiring an open browser tab.
Ambiguous external changes block recovery and retain both snapshots.

Shared skills follow automatically on every paired computer, including later
pairings. The only destination is `HOME/.agents/skills`. Coding-agent detection
and executable availability do not gate it. Other known personal directories
remain visible with their origin; synchronization there is deferred. Codex
built-ins are discovered directly under `CODEX_HOME/skills/.system` and remain
read-only. Ordinary Codex legacy personal skills are distinguished from them.
No complete native plugin-registry discovery is claimed.

A same-name, complete equal folder joins using external ownership metadata,
without rewriting its files or adding markers. Portable case and Unicode aliases
retain their original spelling. Differing complete folders, including binary or
hidden supporting files, remain intact and produce a computer-specific conflict.
Other skills continue synchronizing. Copied edits use the existing immutable
revision outbox and expected-base conflict protocol.

The computer menu can use shared, publish this computer's version everywhere,
or keep its current name and contents as a durable local exception. Keeping a
local version also works outside conflicts. Links detach into independent copies
before shared cache changes can affect the local version. Rejoin checks both
revisions and preserves old-name folders outside discovery after a shared rename.
Scope resolution retires only that computer's conflicts for that skill; unrelated
conflicts remain open. Replayed publications cannot bypass a pending scope change.

Stop-sharing explicitly chooses independent copies everywhere, or one named
keeper with clean shared installations removed elsewhere. The policy survives
offline time. Existing exceptions remain independent; unsent or dirty versions
block removal and remain actionable. Stopped content retains its shared history.
Explicit sharing can reuse a stopped original identity without republishing the
old clean cache over the chosen content. Stop-operation receipts remain replayable
across later sharing. Delete remains a separate version-checked action.

A keeper offline before its first synchronization receives the retained immutable
revision on reconnect. An unequal same-name folder blocks retention as a conflict.
The stopped detail and computer attention link expose guarded local/shared choices.
Using shared finishes an independent retained copy without restarting sharing,
and retains the displaced original. Built-in/plugin origin guards also apply to
scope-resolution requests sent directly to the API.
Keep-all preserves existing copies, as specified in the product decision. It does
not install a newly private copy on a computer that never received the skill.
That computer reports "No existing copy" rather than falsely claiming retention.

The Library combines shared records and computer-specific identities with scope
and owner labels. Following and known equal legacy aliases do not create duplicate
rows. Details show content, delivery, source locations and exceptions. Computers
report connectivity, readiness and attention instead of installation checkboxes.
Rare sharing, exception, stop and delete actions are in keyboard-accessible menus.
Revision IDs, protocol details and raw paths are collapsed. Drafts remain intact
when newer revisions arrive. The existing visual tokens and layout are retained.

## Migration and retained data

Server migration `008_AutomaticSkillSharing.sql` adds current sharing policy and
idempotent sharing-operation receipts. Existing per-target selections and reports
remain as historical metadata. New desired delivery is derived from membership;
the old selection mutation returns HTTP 410. Private inventory reports contain no
skill bodies. Scope guards reject stopped or exception publications before incoming
content is staged, and check again transactionally at acceptance.

Existing shared deployments already within `.agents/skills` transfer their registry
key to the generic destination without rewriting files. Legacy marker ownership
retains the original marker target. Subsequent guarded reconciliation can convert
links or move former generated names without leaving a second installation.
Deployments elsewhere are relinquished in place; their links materialize into
independent copies. No destructive cleanup of other personal roots occurs.
If a legacy link cannot detach safely, the companion stops that reconciliation
cycle before updating the shared cache. Repairing the unsafe parent or filesystem
access allows a later cycle to finish migration. A link cannot keep consuming new
cache bytes while claiming to be independent. Copies remain independent already.

New personal IDs are random and persisted per inventory; old IDs remain intact.
Known import provenance hides only complete equal aliases. Historical promotion
receipts connect matching local sources to their shared record without merging
unrelated equal names. Different old copies retain their identities and bytes.
Owned copied revisions, displaced folders, interrupted stages and local deleted
folders have no automatic expiry. A cross-filesystem private deletion fails safely
instead of erasing the original. Upgrade all paired companions together; older
companions still implement the obsolete per-target workflow.

## Delegation and review

Live T3 orchestration capabilities confirmed `codex` / `gpt-6.1-sol` with the low
reasoning option. Three native workers used that model at low reasoning with
strictly disjoint ownership: discovery/private inventory and tests; filesystem
ownership and integration tests; web workflow and its tests. The coordinator owned
shared contracts, migration, server policies, reconciliation, integration, living
handoff and final acceptance. No worker edited generated output by hand.

Read-only review found renamed-exception lookup, unresolved copied-edit conflicts
and interrupted private mutation recovery gaps. Each was corrected with regression
coverage. Expanded tests caught a re-sharing cache rollback, also fixed and tested
through restart and another cycle. A separate T3-owned low-reasoning review found
completion-before-outbox-retirement on retention; repeated cleanup and reordered
completion repair that interruption window.

The final retention review found a false success for a never-synced keeper with
an unequal name collision. Explicit complete-folder comparison, guarded one-time
replacement and stopped-skill attention links address it with integration and web
coverage. The coordinator added a regression against publishing built-in contents
through a handwritten scope-resolution request.
One final review suggested materializing keep-all on never-synced computers.
The explicit existing-copies product decision takes precedence; the missing-copy
status and restart regression address the false-success part of that finding.

## Acceptance

Toolchain verified: Node `24.18.0`, pnpm `11.9.0`, .NET SDK `10.0.112`.

| Check                                | Result                                                                                                       |
| ------------------------------------ | ------------------------------------------------------------------------------------------------------------ |
| `pnpm restore`                       | Passed with locked dependencies and advisory audit enabled                                                   |
| `pnpm build`                         | Passed; portable .NET build has zero warnings/errors; existing Vite chunk/SignalR annotation warnings remain |
| `VITEST_MAX_WORKERS=2 pnpm test`     | Passed: 448 runtime, 5 portable tray and 123 web tests                                                       |
| `pnpm lint`                          | Passed                                                                                                       |
| `pnpm format`, `pnpm format:check`   | Passed; shared Prettier and C# rules applied                                                                 |
| `pnpm api:refresh`, `pnpm api:check` | Passed; generated C# OpenAPI and TypeScript checked for drift                                                |
| `pnpm contracts:check`               | Passed; four event schemas compile and three synthetic event records validate                                |
| `pnpm test:format-hook`              | Passed all 10 real-commit formatting and unstaged-preservation cases                                         |
| `git diff --check`                   | Passed                                                                                                       |
| Real-server browser acceptance       | Passed all checks in `tests/end-to-end/skill-library-browser-check.mjs`                                      |

The activity event schema has no current C# producer. The contract script checks
its schema only and does not validate server emission.

Restore initially exposed the existing SignalR Client `10.0.12` advisory. Agent
and runtime-test references and lockfiles now use patched `10.0.13`, as recorded in
[GHSA-334f-vvp4-7g6p](https://github.com/advisories/GHSA-334f-vvp4-7g6p).
The audit remains enabled. No other toolchain version changed.

Integration scenarios cover missing/equal/differing complete folders, portable
aliases and binary assets, edits from either computer, private same-name locals,
same-identity sharing, stale revision guards, local exception/rejoin/restart,
both stop choices and offline/dirty copies, an uncached keeper, stopped-name
collision resolution, pending-publication retirement, built-in origin guards,
legacy copies/links and failed detachment before cache updates.

T3 preview was attempted first. `preview_open` returned:
`Preview automation open failed: This host blocks the sandbox T3's browser runs in (AppArmor on Ubuntu 23.10+).`
The repository's documented standalone Playwright workflow provided the fallback,
using `stage05-fixture.py`, a real isolated server and two foreground companions.
The complete browser run verified private supporting-file edits with CRLF/binary
preservation, read-only Codex built-ins, automatic installation and collision
resolution, keyboard save, remote-arrival draft preservation, explicit retention,
exception preservation, computer inventories and no page errors. Desktop and
390-pixel views were inspected, including internal dialog overflow checks.
Evidence: [Library](../evidence/skill-library/library.png),
[shared delivery](../evidence/skill-library/shared-delivery.png),
[narrow skill](../evidence/skill-library/narrow-skill.png),
[retention dialog](../evidence/skill-library/stop-sharing.png),
[narrow retention](../evidence/skill-library/narrow-stop-sharing.png),
[computers](../evidence/skill-library/computers.png).

All fixtures use disposable homes, synthetic skills and private isolated server
state. No real personal skill folder, native lifecycle registration, merge or
release is part of this work. Native Windows notification,
ACL, lifecycle and physical Linux systemd/lingering checks remain unverified.
A physical second computer and running-provider reload behavior are also
unverified. Applied status establishes files on disk only.

## PR

Implementation and acceptance are complete in
[PR #22](https://github.com/Wiktor102/skills-sync/pull/22), open for review against
`main`. Implementation commit `3c579acb7f766022e98f87339f5ce29a4e57830c` has exact
parent `1614d878decacaa1a98ea15fe59ad9beef75fe9b`, still the current main base.
Husky formatted the staged web and C# files during the commit. The PR is linked
to its T3 thread. This documentation follow-up records publication; no merge or
release was performed.

## Six review fixes, 2026-10-17

This follow-up updates existing PR #22 in its clean app-owned worktree on
`feat/automatic-skill-sharing`. Local HEAD and the remote PR head both started at
`056a10933c72eb5cfc7f9f1d23039311276ffdd3`. The PR targets `main`; its exact
implementation base and merge base remain
`1614d878decacaa1a98ea15fe59ad9beef75fe9b`. There is no pending parent or stack.
The fixes preserve the existing history. No merge or release is authorized.

The owner confirmed that automatic delivery, local exceptions, direct personal
editing and one `.agents/skills` destination remain the product contract.

- Folder ownership is exclusive. Equal complete personal folders still join a
  single shared identity without rewriting bytes. Competing registry claims
  block adoption and edit uploads. Keeping either competing identity local
  relinquishes every claim to that folder and retires their deployment outbox
  entries. A durable computer-local path reservation prevents another identity
  from reacquiring equal bytes, including after restart, canonical updates or a
  rename into a temporarily absent exception path. Existing completed exceptions
  backfill this reservation from their retained local association.
- Deleted shared details retain computer delivery controls. Library and computer
  attention links expose dirty following copies even when their inventory status
  is `available` and no server conflict exists. The user can keep the version
  locally or discard it. Discard checks the tombstone revision, selection operation
  and exact local identity/revision, then uses the existing recoverable local
  deletion before relinquishing ownership and retiring deployment edits. It
  retains recovery bytes outside discovery. Both choices leave global deletion
  intact; publishing and use-shared controls are absent from this resolution.
- Personal saves remove obsolete files before replacement and prune only known,
  empty prior directories. Both file-to-directory and directory-to-file changes
  recover after interruption. External additions, changed bytes and deletions
  still block recovery and preserve the proposed and previous snapshots.
- Temporary writes use short operation-specific sibling filenames. Valid long
  filenames retain their bytes and platform-supported executable flags. Recovery recognizes legacy
  temporary names and avoids probing invalid overlong legacy suffix paths.
- Process acceptance now verifies automatic complete-folder delivery and applied
  acknowledgements under `.agents/skills`, without target selection. Personal
  discovery metadata replaces the obsolete import request. Legacy Claude roots
  are asserted empty of new deliveries. Existing outage, conflict, tombstone,
  restart and protocol checks remain.
- Deliberately blocked-save tests accept `IOException` or
  `UnauthorizedAccessException`, preserving every recovery and intervening-edit
  assertion for Linux and Windows.

Live `orchestrator_capabilities` confirmed provider `codex`, model `gpt-6.1-sol`
and `reasoningEffort=low`. Three workers used that model with disjoint shared
worktree ownership for deployment ownership, local save/recovery, and React UI
and their tests. The coordinator owned server action semantics, reconciliation,
process/browser acceptance and this handoff. A fourth low-reasoning read-only
review found the absent-path rename case, now covered by a regression. The
coordinator inspected the combined diff and corrected the UI fixture to match
real dirty inventory metadata. No migrations, shared contracts or generated
files changed.

Coordinator acceptance used Node `24.18.0`, pnpm `11.9.0` and .NET SDK
`10.0.112`. Locked restore and advisory audit, build, lint, formatting, generated
API drift and contract checks passed. The web suite passed all 126 tests and the
portable tray suite passed all five. The standalone runtime suite passed all
465 tests. A combined `pnpm test` invocation had already passed web and tray,
then ended with SIGTERM before a runtime result; that incomplete invocation is
not counted as a runtime pass. The completed standalone run supplies the result.
The final build and 108-test affected-runtime rerun cover the shared naming helper
and the platform-aware executable-bit fixtures after that full run.

All ten real-commit formatting-hook cases passed with Husky enabled. The Linux
`stage08-process-check.py` run passed on two current-build companions, including
automatic complete delivery, copied filesystem edits, actual server outage,
durable outbox/restart, concurrent conflict/keep-both, tombstone/restore, automatic
personal metadata, content isolation, protocol rejection and durable restart.
All eleven operations tests and `stage08-restore-check.py` passed, covering
stopped backup, fresh login, historical/conflict/tombstone bytes, idempotent replay
and credential recovery. The local process run used the same build on both computers;
distinct-version peer coverage remains in process CI.

Real-server browser acceptance passed both the existing complete skill-library
workflow and new `deleted-skill-browser-check.mjs`. The new check suspends only
its own disposable companions, edits both delivered copies, deletes the shared
record before capture, and verifies reachable Library attention links, explicit
keep-local on one computer, discard on the other, exact retained bytes and an
unchanged global tombstone. Desktop and 390-pixel screenshots were inspected;
no page errors or horizontal page overflow occurred. Evidence:
[deleted copy controls](../evidence/skill-library-deletion/deleted-dirty-desktop.png)
and [narrow controls](../evidence/skill-library-deletion/deleted-dirty-narrow.png).
The existing browser script accepts `EVIDENCE_DIR` so fresh checks can preserve
historical committed screenshots. Its latest additional evidence is outside Git
under `/tmp/pr22-fixes-library-evidence`.

T3 preview was tried first and returned:
`Preview automation open failed: This host blocks the sandbox T3's browser runs in (AppArmor on Ubuntu 23.10+).`
The documented standalone Playwright workflow was used. All checks used disposable
synthetic roots; no real personal skill folder or host lifecycle registration
changed. Native Windows execution was unavailable locally. The portable Windows
and Windows process CI jobs must verify the adjusted recovery assertions and
automatic workflow. Native Windows lifecycle/notifications, physical Linux
lifecycle, a second physical computer and running-provider reload remain
unverified. The unchanged package/onboarding failures captured on the starting
head in `/tmp/pr22-package.log` and `/tmp/pr22-onboarding.log` are outside these
six findings; this follow-up does not claim to repair those failures.

No migrations, transport contract changes, hand-edited generated output, merge
or release are part of the follow-up.

The fixes and regression evidence are committed in
`6c915122d9f98a9a6b79073aeca8ee154f6905b8`, whose exact parent is the reviewed
`056a10933c72eb5cfc7f9f1d23039311276ffdd3`. The ordinary Husky commit hook
formatted the ten staged web/repository files and eight staged C# files and
completed successfully. This documentation follow-up records the final checks
and publication to the existing PR; the implementation base remains
`1614d878decacaa1a98ea15fe59ad9beef75fe9b` with no pending parent or stack.

## Stopped-sharing follow-up, 2026-10-17

The next four review fixes continue PR #22 on the same branch and worktree.
Local HEAD and remote PR head both started clean at
`9cfe7846aaf79b9378e26ba44750f71d4bf5c8f4`. The target is `main`, and the exact
implementation base and merge base remain
`1614d878decacaa1a98ea15fe59ad9beef75fe9b`. There is no pending parent or stack.
The original six fixes and their history remain intact.

- Conflict resolution cannot replace a stopped canonical revision. Both
  keep-canonical and use-incoming check sharing scope before staging and again
  inside the mutation transaction. Pending keepers can still explicitly replace
  a differing folder with the retained revision after restart. Keep-both remains
  an explicit new shared identity, and accepted resolution retries still replay
  after sharing stops.
- A failed local deletion cancels its pending journal only when neither a move
  nor an external edit occurred. The source must still match its complete
  fingerprint and no retirement destination may exist. Untouched sources remain
  readable and editable immediately and after restart. Cross-filesystem moves
  still fail safely; this change does not implement a non-atomic copy/delete.
  Uncertain or changed sources retain the existing recovery safeguards.
- Surviving personal originals appear in Library and Computers when their
  linked shared identity is stopped, deleted or absent. Their direct local route
  supports reads and private edits. The source association remains as provenance;
  current sharing state controls visibility. Active originals remain represented
  by the shared row, and aliases retain their existing treatment.
- Stopped local exceptions and source originals offer an explicit Share across
  computers action with the current local revision. Promotion retires only the
  promoting computer's completed exception and path reservation. Same-identity
  promotion rejoins that identity; a separately retained local identity creates
  a new shared record while the old global policy remains stopped. Both paths
  require complete-folder equality before adoption and preserve other computers'
  independent exceptions. Restart and exact request replay do not roll back the
  newly shared version or reattach the retired identity.

Live provider discovery again confirmed `codex`, `gpt-6.1-sol` and low reasoning.
Three workers owned disjoint server conflict, adapter deletion and React files.
The coordinator owned the explicit promotion transfer across server and companion,
real-server integration and browser checks, and final integration. A fourth
low-reasoning worker reviewed the combined changes without editing. The coordinator
reviewed the final diff and added coverage for a freshly read local revision newer
than the last deployment observation. No migrations, shared transport contracts
or generated files changed.

Acceptance used Node `24.18.0`, pnpm `11.9.0` and .NET SDK `10.0.112`.
Locked restore, the Release build, lint, formatting, API drift and contract checks
passed. The complete suite passed 477 runtime tests, 133 web tests and five
portable tray tests. After the final promotion bookkeeping and source-provenance
adjustments, the build and all 74 affected runtime tests passed again. All ten
real-commit formatting-hook cases passed with Husky enabled.

Linux real-process acceptance passed automatic complete delivery, peer edits,
outage/outbox/restart recovery, concurrent conflict/keep-both, tombstone/restore,
personal isolation, protocol rejection and durable server/client restart.
The process check now compares the discovered personal directory with `samefile`
instead of path spelling, fixing the prior Windows process assertion while
retaining the automatic workflow. The runtime regression exercised an actual
cross-filesystem refusal between `/dev/shm` and the disposable application data
root, including exact binary bytes, executable mode, restart and subsequent edit.
Portable tests also cover a blocked retirement parent and interrupted recovery.

Fresh real-server browser acceptance covers a surviving original reached through
both Library and Computers, a private edit that leaves the retained peer unchanged,
and explicit stopped-exception promotion with successful folder adoption. Desktop
and 390-pixel screenshots were inspected without page errors or horizontal
overflow. Evidence is in
[the original's Library entry](../evidence/skill-library-retention/surviving-original-library.png),
[the re-share menu](../evidence/skill-library-retention/stopped-exception-reshare.png)
and [the narrow menu](../evidence/skill-library-retention/stopped-exception-reshare-narrow.png).
The repeatable check is `tests/end-to-end/stopped-sharing-browser-check.mjs`
against `stage05-fixture.py` with disposable synthetic homes.

T3 preview was tried first and again reported the explicit host AppArmor sandbox
failure recorded above. The documented Playwright fallback supplied browser
acceptance. No real personal folders, OS registration or lifecycle settings changed.
Native Windows execution remains unavailable locally. Previous Windows CI logs
showed five unchanged `UpdaterTests.EffectiveEnvironmentUsesSystemctlShellEscaping`
failures involving Linux-style home paths. Those tests and the earlier unrelated
package/onboarding failures are outside this follow-up. A new Windows CI run must
validate the portable changes and corrected process assertion. Physical-device,
native lifecycle, provider reload and release gates remain open. The earlier
backup/restore results were not rerun for these changes. No merge or release was
performed.

Implementation and regression evidence are committed in
`f7082483be13274e282195de4647e34b18260163`, whose exact parent is
`9cfe7846aaf79b9378e26ba44750f71d4bf5c8f4`. The ordinary Husky hook formatted
seven staged web/repository files and nine C# files successfully while preserving
the unstaged handoff. This documentation follow-up records the completed checks
and publication to existing PR #22. The implementation base remains
`1614d878decacaa1a98ea15fe59ad9beef75fe9b`; no merge or release is authorized.
