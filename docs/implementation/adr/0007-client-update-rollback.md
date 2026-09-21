# ADR-0007: Client update and rollback

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

The dashboard can request an update while a client is offline, while it has pending local edits, or while Windows has the old executable open. Replacing the running executable in place makes interruption and rollback unreliable. A client update must not discard enrollment, configuration, or the durable outbox.

## Decision

Clients install immutable, versioned directories. A signed release manifest names the version, platform, architecture, hashes, protocol range, and trust key identity. A separate updater helper verifies the manifest and artifact, stages the new directory, records a checkpoint, and asks the agent to stop cleanly. The helper switches the active version, restarts the agent, and waits for a local health signal plus a bounded server acknowledgement window.

If verification, startup, compatibility, or health fails, the helper returns to the last known-good directory and records the failure. The old directory remains available until the new client passes health checks and the retention policy allows cleanup. Windows file locks are handled by the external helper and versioned directories, not by self-overwrite.

Update jobs are authenticated owner operations with one durable job per device and idempotent delivery. Offline devices retain a queued job. A cancelled queued job cannot start later. The update process preserves the client database, outbox, local edits, enrollment, and configuration. Destructive migrations are not accepted while rollback is advertised.

## Consequences

- Failed updates have a bounded recovery path without requiring the server to run shell commands.
- Disk usage temporarily includes two client versions and staged artifacts.
- The dashboard must distinguish queued, downloading, verifying, restarting, healthy, failed, and rolled-back states.
- Production signing, key rotation, release hosting, and downgrade policy remain operational inputs rather than test fixtures.

## Checks for later stages

Stage 07 must run real v1 and v2 processes from versioned directories and inject failure after stop, before restart, and during rollback. It must verify invalid signatures, tampered hashes, incompatible protocol ranges, duplicate jobs, offline delivery, locked files, and preservation of pending edits. Stage 08 must test both Linux and Windows process replacement where hosts are available.
