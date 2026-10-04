# Stage 01: server persistence, login and pairing

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/00.md. Verify stage 00 commits.

## Outcome

A real persistent single-user server with authenticated browser access, secure device enrollment, scoped device credentials and revocation. No skill synchronization yet.

## Work

- Implement versioned SQLite schema/migrations for owner account, sessions where applicable, pending pairings, devices, credentials and audit events. Plan transactional migration and backup handling.
- Add controlled first-run account setup using a local/console bootstrap secret. Password hashing, login/logout, expiry, throttling, secure cookies and CSRF defenses must be real.
- Implement short-lived one-use device pairing. A device gets a high-entropy pending credential plus human-friendly code/link. The authenticated owner approves or rejects it. Failed/expired/replayed requests cannot enroll.
- Issue device-specific revocable credentials; scope device endpoints to the calling device. Store server-side verifiers rather than unnecessary plaintext bearer secrets. Define rotation.
- Implement version/capability negotiation, authenticated heartbeat/status, pending/approved/revoked device listing and a bounded audit trail.
- Add authenticated SignalR connection and event contract. Revocation invalidates live connections and future calls. Event delivery is not treated as durable business acknowledgement.
- Wire minimal real login/setup/pairing/device approval screens into the shell, keeping full dashboard work for stage 05.
- Document TLS/reverse-proxy setup, trusted forwarded headers and local development configuration. Bind development endpoints safely; do not silently disable security in production.
- Regenerate client contracts and verify authorization for every route/event.

## Delegation

Separate `gpt-6.1-sol-low` workers can own persistence/auth, pairing/device endpoints and minimal frontend wiring after contracts are agreed. The coordinator reviews authentication boundaries and migrations. Request adversarial review from a `gpt-6.1-sol-low` worker not owning auth.

## Acceptance

Test bootstrap takeover prevention, wrong password/throttling, logout/expiry, CSRF and unauthorized API access. Test pairing expiration/replay/denial, duplicate approval and revoked tokens. A device cannot impersonate another device or create an administrative update request. Confirm revocation closes or invalidates active SignalR access.

Use real SQLite and an actual test server for integration cases. Validate restart persistence. Verify logs and frontend errors contain no secrets. No hardcoded default credentials.

## Finish

Create stage PR and handoffs/01.md. Include setup commands, auth flow, checks and any TLS/host prerequisites. Do not claim sync exists yet.
