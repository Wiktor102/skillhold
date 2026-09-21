# Stage 02: canonical library and revision history

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/01.md. Verify predecessor commits.

## Outcome

An authenticated canonical library with complete skill folders, revision history, safe import/export and filesystem-change ingestion. All mutations use the same revision protocol.

## Work

- Implement stable skill IDs, metadata/frontmatter extraction, portable manifests, file hashes, immutable snapshots, revisions, operation IDs and tombstones.
- Provide library list/search/detail, text/binary file reads, create/edit/rename/delete, import/export, history and restore endpoints. Restore creates a new revision; it does not rewrite history.
- Support local folder import through CLI/server-side explicitly approved path and safe archive upload through the web API. Arbitrary server path browsing is not an import shortcut.
- Include all supporting files. Validate size/count limits, traversal, archives, reparse/symlink escapes, case/Unicode collisions and Windows-portable names. Define executable-bit handling.
- Do not execute imported scripts. Treat remote/source provenance as metadata, not instruction authority.
- Support browsing the user's own library and imports. A public marketplace and automatic upstream updates are out of scope.
- Implement expected-base-revision checking and idempotent operations. Preserve competing incoming revision snapshots in conflict records. Resolve keep canonical/use incoming/keep both without dropping concurrent later changes.
- Implement recoverable DB/file-store journaling and staging. Include crash injection at meaningful boundaries.
- Watch the ordinary canonical directory for external edits using stable rescans. Persist an identity mapping across renames. Reconcile at startup and periodically; avoid self-write loops. Invalid edits preserve the last valid published revision and show actionable status.
- Add durable change log/cursor API for upcoming agents. Notifications reference committed changes only.
- Regenerate API types. Minimal developer screens or command-line probes are sufficient; full UI comes in stage 05.

## Delegation

Workers: manifest/path validation and snapshots; library APIs/data; watcher/recovery. Coordinator owns shared transaction boundaries and resolves overlaps. Independent review focuses on loss and traversal.

## Acceptance

Import a multi-file skill with a script and binary asset; export reproduces bytes and allowed mode metadata. Exercise same-name distinct IDs, rename, restore and delete. Verify stale/duplicate writes and conflict resolution races. Invalid archive paths and case collisions fail before publication.

Crash between staging, file publication, database update and acknowledgement; restart yields recoverable consistent state. Lost watcher events are found by reconciliation. Editor rename/write cycles do not create spurious permanent deletions. External file edits generate one logical revision without infinite self-events.

## Finish

PR and handoffs/02.md document schema, revision protocol, recovery design, accepted format/limits and measured tests. Do not declare cross-machine sync complete.
