# ADR-0001: Single server authority

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

Skillhold has one always-on Linux server and one or more client agents. Clients can be offline, restart during a write, or observe the same filesystem through more than one coding agent. Treating a client cache as authoritative would make those cases depend on timing and would allow an old device to resurrect a deletion.

The server also needs a clear boundary between shared skills and the machine-local skills that belong to one device.

## Decision

The server is the authority for shared skill identity, canonical revisions, tombstones, device enrollment, desired deployment state, and the audit trail. A shared skill is accepted only by a version-checked server mutation. A client stores a cache and an outbox, never a second canonical copy.

Clients may continue to read and edit a local working copy while disconnected. They must preserve the edit in the durable outbox and reconcile it against the server revision after reconnect. A SignalR message can prompt reconciliation, but receiving that message is not required for correctness.

Machine-local skills remain owned by their device. The server may store inventory metadata and delivery status, but it does not copy their contents into shared revisions or backups. Promotion to shared scope is an explicit operation that creates a new server-owned skill.

## Consequences

- Shared writes have one ordering point and one source for revision checks.
- Device status distinguishes server acceptance from local application.
- A device can be offline without silently replacing a newer server revision.
- The server is a required dependency for shared conflict resolution and for explicit local-only read or edit requests.
- Backup and restore must cover the server database and canonical snapshot files together.

## Checks for later stages

Stage 01 must reject unauthenticated or stale shared mutations. Stages 02 and 03 must demonstrate that restart, duplicate submission, offline edits, and dropped events do not create a second authority. Stage 08 must verify a restore into a fresh server instance before calling shared data recoverable.
