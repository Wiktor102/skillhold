# ADR-0002: Immutable revisions and whole-skill conflicts

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

A skill is a folder, not only one Markdown file. Supporting scripts, references, templates, binary assets, executable bits, and line endings all matter. File-by-file last-writer-wins would make a partial snapshot look complete and could lose a file that another device added.

Clients can also submit the same operation again after a lost response. Revision checks and idempotency must therefore be part of the data model, not a UI convention.

## Decision

Every accepted shared mutation has an immutable revision ID, a complete validated manifest, and the bytes needed to materialize that revision. The mutation carries an operation ID and an expected base revision ID. The server accepts it once, records the operation result, and returns the same result for a retry of that operation ID.

The stable skill ID is separate from its name and path. A rename keeps the skill ID. Deletion creates a revisioned tombstone. Tombstones remain until the documented device-expiry or full-resync policy makes collection safe.

If the expected base is stale, the server preserves both the current canonical revision and the incoming complete revision in a conflict record. The initial conflict unit is the whole skill. Resolution is another version-checked mutation that chooses the canonical version, chooses the incoming version, or creates a new skill from the incoming version. It never edits an old revision in place.

The manifest validator rejects traversal, absolute, UNC, device, alternate-data-stream, unsafe control, reserved-name, trailing-dot or trailing-space paths, case or Unicode collisions, escaped symlinks or reparse points, excessive file counts, and excessive total size before a revision is published.

## Consequences

- History and audit records can refer to stable immutable content.
- A conflict cannot silently discard a complete folder.
- Storage grows with revisions until a retention policy is implemented and verified.
- Whole-skill conflicts are simple and safe, but they can ask a user to resolve unrelated files together. File-level merge is deliberately deferred.
- Hashing and materialization must preserve raw bytes, line endings, and the declared executable bit where the target supports it.

## Checks for later stages

Stages 02 and 03 must test concurrent edit, rename-versus-edit, delete-versus-edit, retry after a lost acknowledgement, and tombstone handling. Each test must show either convergence or a retained conflict. No test may use wall-clock last-writer-wins as the conflict rule.
