# Stage 03: durable device synchronization

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/02b.md. Verify dependency commits and use the Skillhold naming contract recorded there.

## Outcome

The portable Skillhold background service can pair, run in the foreground and synchronize shared skill folders bidirectionally with the real server. Windows and Linux use the same portable core. OS installation comes later.

From stage 03 onward, call the Skillhold synchronization process the "background service" in documentation and user-facing text. Earlier documents and existing code paths may call it the "agent". References to coding agents and implementation workers keep their existing meaning. This terminology does not require a Windows Service implementation.

## Work

- Implement the background service CLI for pairing, run, status and diagnostics with explicit config/data-root overrides suitable for tests. Protect credentials and redact output.
- Add local SQLite state, immutable outbound snapshots, durable outbox, operation deduplication, cursors and per-skill bases. Keep queue state separate from mutable working files.
- Download and validate complete manifests/content, stage safely, apply with recovery journal and acknowledge actual results.
- Filesystem edits debounce into operations. Periodic scans recover missed events. Own-write detection must not drop unrelated external writes during application.
- Reconnect and restart reconcile both local edits and server changes. Do not download over dirty content before preserving it. Handle revisions, renames, tombstones and conflict states.
- Use HTTP for uploads/downloads and SignalR as a prompt to reconcile. Handle dropped, duplicate and out-of-order events. Implement retry/backoff and bounded transfers.
- Report connected/offline, pending work, conflict and local applied revision accurately. Automatic personal-folder delivery is stage 04.
- Implement base-version capabilities and explicit errors for unsupported protocol versions.
- Create a test harness with two or more background service processes with isolated roots and databases. Include process restart and fault injection, not only pure mocked transport.
- Keep device-local personal skill content out of this shared cache; its inventory/deployment support comes next.

## Delegation

Workers: local state/outbox/scanner; transport/reconciler; process integration tests. Coordinator approves state transitions and reviews locking/idempotency. Do not independently invent conflicting protocol changes.

## Acceptance

Run a real server and two isolated clients. Edit on A, verify server acceptance and B's byte-identical copy plus acknowledgement. Repeat Linux/Windows CI where possible.

Exercise simultaneous edits, offline edit/reconnect, rename-vs-edit, delete-vs-edit, duplicate submission after lost acknowledgement, events out of order, watcher loss and service crash during application. Each case converges or exposes a preserved conflict; no edit disappears. Revoke one client and prove both HTTP and live access stop.

Record timings without promising an unmeasured SLA. No need to install on actual personal machines.

## Finish

Create PR/handoffs/03.md with state machine, failure-test results and prerequisites for adapters. The background service may still run manually; say so.
