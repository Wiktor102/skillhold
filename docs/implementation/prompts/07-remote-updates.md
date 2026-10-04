# Stage 07: dashboard-driven client updates

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/06.md. Verify dependency commits and reuse release verification primitives.

## Outcome

The authenticated owner selects devices and a trusted release in the dashboard. Each client updates through a recoverable helper, reports progress and rolls back a failed start. Offline devices retain queued jobs.

## Work

- Build release catalog and signed manifest consumption: version, platform, architecture, hashes, protocol compatibility and trust key identity. Document key rotation/revocation and downgrade policy.
- Add owner-only update-job API, device-targeted command delivery, durable per-device checkpoints and audit events. Background services cannot create jobs or request arbitrary binaries/commands.
- Dashboard: client versions, release compatibility, selection, Update selected devices, queued/downloading/verifying/restarting/healthy/failed/rolled-back states and concise error details.
- Implement separate updater helper and single-job locking. Verify/download/stage while old version runs; quiesce safely; preserve state; stop the background service and tray as appropriate; switch version; restart; wait for actual health; roll back if needed.
- Handle Windows locked files using versioned install directories and an external helper/supervisor. Avoid relying on a process overwriting its own executable.
- Persist update checkpoints so interruption/reboot resumes or returns to known-good state. Preserve offline sync outbox, local edits, enrollment and configuration.
- Treat lost network after restart differently from a dead process. Define local health vs server acknowledgement and a bounded recovery policy.
- Compatibility/migrations: keep automatic client migrations reversible or backward-readable. Do not promise rollback over destructive schema changes. Server version must support the client's old/new protocol range.
- Repeated clicks, duplicate delivery and reconnect reuse the same job. Offline targets remain queued honestly. A cancelled queued job cannot start later.
- GitHub Actions builds/test-signs release artifacts for CI. Production signing uses configured secrets only. Prepare release workflow without publishing a production release.
- Server self-update remains out of scope; document manual server upgrade and compatible client rollout sequence.

## Delegation

`gpt-6.1-sol-low` workers own the job/catalog backend, updater lifecycle, and dashboard integration/tests. The coordinator owns the trust/compatibility boundary and reviews every command execution path. A separate `gpt-6.1-sol-low` reviewer attacks rollback and device authorization assumptions.

## Acceptance

Launch actual test background service v1/v2 processes from versioned directories. Trigger an update through real API/UI and verify version/health/state preservation. Test invalid signature, tampered artifact, wrong architecture, incompatible protocol, interrupted transfer, failure after old process stops, duplicate job, file lock, offline device, failed health, rollback and interruption during rollback.

Use fixture keys in tests and prove unsigned artifacts are rejected. Verify outstanding local edits survive successful and failed updates. An unauthorized or revoked device cannot cause an update.

Run native Windows/Linux process replacement tests where available. A mocked update-state transition is insufficient proof.

## Finish

PR/handoffs/07.md include state diagram or transition table, actual process test results, trust/rollover setup and remaining real deployment prerequisites. No production signing key, publication or real-device update without authorization.
