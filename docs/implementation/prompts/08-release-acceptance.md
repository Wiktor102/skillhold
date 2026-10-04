# Stage 08: integrated acceptance and release candidate

Read ../SHARED-BRIEF.md, ../REVIEW-CHECKLIST.md, ../PROGRESS.md and every prior handoff. Verify all required stages are present; do not trust completion labels blindly.

## Outcome

A reviewed release candidate with integrated failure tests, verified platform coverage, practical installation/recovery documentation and a truthful list of remaining prerequisites. Fix defects discovered during this stage.

## Work

- Audit requirements against implementation, with special attention to scope isolation, copy-mode external edits, dirty editor buffers, ownership, auth and update rollback.
- Run end-to-end tests with a real server and multiple independently persisted clients. At least Windows and Linux process coverage is required for a complete platform claim.
- Exercise fresh one-command installation in disposable environments; pair, select targets, edit through UI and filesystem, go offline, reconnect, resolve conflict, rename/delete/restore and verify bytes/revisions.
- Verify all-Windows notifications and current desired/applied statuses, including partial device availability. Record true native coverage separately.
- Run complete signed update and rollback workflow preserving pending edits. Exercise compatible server/client version skew.
- Test backup of SQLite plus snapshots/files consistently and restore into a fresh server instance. Define device reconnect/credential handling after restore.
- Review secrets/logging, device authorization, CSRF, path/archives, link ownership, update trust, key rotation and dependencies. Fix concrete problems; avoid speculative feature expansion.
- Inspect dark dashboard in real browser at desktop/narrow sizes. Remove filler copy/title eyebrows if introduced. Check keyboard and accessibility.
- Document architecture, development commands, installation, pairing, ports/VPN/TLS, path overrides, scopes, conflict recovery, notifications, client updates, server upgrades, backup/restore and uninstall.
- Provide operations/runbook.md and a concise release checklist. Prepare artifacts/workflow and release notes, but do not publish.
- Record known limits such as unavailable physical hosts, signing setup, unsupported CPU architectures or agent reload requirements accurately.
- Update implementation progress with delivered, tested and unverified items. Do not mark the product ready while mandatory acceptance is unresolved.

## Delegation

Use `gpt-6.1-sol-low` workers for independent sync/data-loss, install/update/auth, and browser/accessibility audits. Give fixes bounded ownership. Simple, bounded tasks may use `gpt-6-luna-xhigh`. The main agent reproduces important findings, integrates and performs final review.

## Acceptance

All applicable REVIEW-CHECKLIST items are demonstrated or explicitly blocked with evidence. Required test suites pass once after fixes; rerun affected checks as changes require. No disconnected placeholders, fake success buttons, mock-only production flows or undisclosed unsupported platform claims remain.

A release candidate can be prepared without production credentials, but it cannot be described as deployed or fully field-tested.

## Finish

Open final stage PR and handoffs/08.md. Give the user a concise outcome, evidence matrix, remaining deployment inputs and exact commands/actions for first rollout. Do not merge, publish, enroll personal devices or touch actual skills without explicit authorization.
