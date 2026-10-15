# Stage 04: coding-agent deployment and local-only skills

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/03.md. Verify dependency commits.

## Outcome

Shared personal skills synchronize automatically to `HOME/.agents/skills` on every paired computer. Machine-local skills remain at their owning personal location, directly readable and editable through an explicit online request.

## Work

- Discover documented personal roots and honor account and coding-agent home overrides. Scan configured Codex `skills/.system` directly as read-only built-ins, while ordinary Codex `skills` entries remain personal. Never recursively scan projects or claim complete native plugin discovery.
- Register personal metadata automatically without modifying or copying discovered files. Keep stable per-device IDs and revisions outside skill files. Read and edit personal contents directly at the safe owning location; system/plugin sources permit read only.
- Use one generic `agents` delivery destination at `HOME/.agents/skills`, even without a coding-agent executable. Other discovered personal roots stay visible and untouched. Remove per-agent selection from the product workflow.
- Synchronize complete folders including hidden, binary and supporting files. An equal same-name folder can follow shared content without a rewrite. A differing folder requires explicit resolution with current shared and local revisions.
- Support durable same-name local exceptions through the computer menu, plus explicit use-shared and use-local-everywhere resolution. Preserve exceptions across shared changes, stop-sharing, deletion, reconnect and restart.
- Sharing preserves conceptual identity. Stop-sharing explicitly chooses keep-all or keep-one; persist intent for offline computers. Retain chosen local files and remove only clean owned installations elsewhere. Dirty or unsent removals require attention and a keep-local path. Deletion is a separate action.
- Preserve exact deployment ownership, external edits, durable operation replay and crash recovery. Server-mediated private reads/edits are bounded, authorized, online-only and never retained as shared content.
- Migrate sharing metadata with v008 while retaining legacy selections and observations. Relinquish old per-agent owned installations as independent same-path copies before shared cache updates, materializing links. Do not clean up other roots destructively or guess merges between differing historical import copies.
- Require all paired companions to upgrade together. Legacy per-target clients cannot safely participate in the new workflow.
- Expose inventory locations, shared relationships, desired scope actions and honest file application acknowledgements for the dashboard.

## Delegation

Assign workers distinct adapters/platform checks, common deployment engine and personal scope workflow/tests. Coordinator owns adapter interface, ownership invariants and shared-destination and migration decisions. Independent review targets deletion/copy overwrite risks.

## Acceptance

Use temporary user homes for all discovery roots and the one shared destination. Test configured homes, direct built-in reads, private direct edits, complete-folder equality, differing collisions, same-name exceptions, offline policy replay, dirty removal refusal, stop-sharing retention, separate deletion and interrupted recovery. Test legacy copy/link detachment before cache updates and preserve all original discovery bytes. Independent inventories discovering identical paths must retain distinct stable IDs.

Personal contents never appear in another computer's cache or shared snapshots before explicit sharing. Sharing preserves identity. Distinguish file application from running-agent reload.

Tests requiring actual installed providers must be marked separately from path-fixture tests.

## Finish

PR/handoffs/04.md include the verified adapter matrix and honest discovery, migration and platform limits. Never test by overwriting the user's real skill directories.
