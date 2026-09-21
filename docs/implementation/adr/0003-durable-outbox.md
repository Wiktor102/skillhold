# ADR-0003: Durable client outbox

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

An agent can lose power after a filesystem write and before the server acknowledges it. A memory-only queue would lose the edit. Downloading the latest server copy on reconnect would be worse because it could overwrite an unsubmitted local change.

## Decision

Each client has a durable outbox in its local state store. An outbox item contains an operation ID, skill ID, expected base revision, complete content snapshot or a durable reference to staged content, manifest hash, creation time, retry state, and the last server result. The operation is written before the agent reports the local change as queued.

The agent retries with bounded backoff. Submission is idempotent by operation ID. An item is removed only after the server has durably accepted it or has returned a terminal, user-visible rejection. Conflict responses stay available for inspection and resolution. Restart, reconnect, and SignalR loss do not clear pending items.

The reconciler does not download over a dirty local snapshot. It first records the local snapshot in the outbox, then compares its base with the server. Event delivery is a hint to run this reconciliation; HTTP reads and the durable cursor remain the correctness path.

Local-only content uses a device-local queue and is never copied into the shared outbox or sent as a shared revision. Credentials and skill bytes are excluded from routine log messages.

## Consequences

- Offline edits survive process restart and transient network failure.
- The client needs quota and cleanup rules for staged snapshots and terminal failures.
- Duplicate requests are expected and must be safe on both client and server.
- A user can see pending work even when the server is unavailable.

## Checks for later stages

Stage 03 must kill and restart an agent at each outbox transition, drop the response after server acceptance, and reconnect after multiple queued edits. The test must prove that no local edit disappears and that duplicate operation IDs do not create duplicate revisions.
