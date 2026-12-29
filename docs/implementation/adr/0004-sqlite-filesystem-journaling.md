# ADR-0004: SQLite and filesystem journaling

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

SQLite metadata and ordinary canonical files cannot be committed in one cross-platform transaction. A process can stop between writing the database and writing a snapshot, or between staging a client deployment and replacing its target. Claiming that a directory rename is atomic on every supported filesystem would hide the failure cases the sync engine must recover from.

## Decision

The server and clients use an explicit journal that records the intended operation, manifest, stage directory, and recovery state. The implementation treats the database and filesystem as two durable resources and makes the ordering visible:

1. Validate the complete manifest and create a journal row in a SQLite transaction.
2. Write bytes into an operation-specific staging directory. Verify size and hash for every entry.
3. Flush files and directory metadata where the platform permits it, then mark the stage prepared.
4. Commit the metadata transaction that points at the prepared snapshot or deployment plan.
5. Materialize the target through the platform adapter, retaining enough prior state for recovery, and mark the operation applied.

Recovery scans journal rows at startup. Prepared work is either completed after revalidation or discarded. An operation interrupted during materialization is resumed or rolled back from its recorded prior state. Journal transitions are idempotent, and a missing or mismatched manifest blocks publication rather than being repaired by guesswork.

The implementation must document the actual durability guarantees of SQLite, POSIX filesystems, NTFS, copy fallback, symlinks, and junctions. It does not claim a universal atomic directory swap.

## Consequences

- Crash recovery is testable as a state machine instead of a collection of timing assumptions.
- Staging consumes temporary disk space and needs bounded cleanup.
- A brief period can exist where metadata says an operation is prepared but a target is not applied. Status must report that difference.
- Restore and backup procedures must include journal state or prove that only completed snapshots are included.

## Update, 2026-12-25: server revisions no longer use a journal

Published revisions never change, so the server does not need a journal to save them. It writes and flushes a private stage, renames it into the revision directory, then commits the SQLite transaction. That commit is the point where the revision counts as saved. A retry checks an existing revision directory and reuses it if it is identical. Startup only clears stages. Damaged or missing content is reported when it is read. Client deployment journals are unchanged.

Existing stores stay readable without migration, and their old journal files are kept but ignored. Older servers require a journal for every committed revision, so they refuse to start once this version has saved one. Rolling back needs a database and store backup from before the update.

## Verification

Tests must inject process termination after each journal transition on Linux and Windows where available. Tests must test copy, symlink, and junction paths separately. Tests must test a backup taken from a consistent journal point and restore it into a fresh server.

## Retained folders

Prior projected and deployed folders stay in owner-only retention outside watched
roots because an editor can write through an old open handle after replacement.
Those late bytes are reachable but are not automatically republished. Include
retained folders in backups and inspect them before manual cleanup; there is no
automatic expiry policy.
