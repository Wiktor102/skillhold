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
