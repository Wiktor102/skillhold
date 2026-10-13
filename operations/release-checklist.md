# Release checklist

Record the candidate commit, platform, command and evidence for each gate. Check a gate only after executing it. [Stage 08 handoff](../docs/implementation/handoffs/08.md) records the current candidate; unresolved native gates prevent a production-ready claim.

- [ ] Pin a reviewed commit and unique release version; verify the PR diff and generated API/event contracts.
- [ ] Pass locked restore, build, full web/.NET tests, lint, formatting, real formatting-hook regressions and dependency vulnerability queries.
- [ ] Pass real two-client process acceptance on Linux x64 and Windows x64, including offline edits, conflicts, tombstones, selection ownership, local-only isolation and restart.
- [ ] Pass browser desktop/narrow dark layouts, keyboard focus, modal containment, remote dirty-buffer retention and session-expiry recovery against real APIs.
- [ ] Pass fresh signed HTTPS client/server installation, pairing, reinstall, repair and preserved-data uninstall in disposable roots.
- [ ] Pass signed replacement, rollback, interruption and reconnect with preserved credentials, pending outbox bytes and local-only content.
- [ ] Verify fresh-server restore of a consistent SQLite/file bundle, hashes, history/conflicts/tombstones and the historical-restore reconnect procedure.
- [ ] Pass Windows App SDK/package and Task Scheduler ownership CI. Separately test real desktop notifications on every enrolled Windows pilot, catch-up, quiet settings, cold activation, logon/session restart and locked-file updater recovery.
- [ ] Test Linux user systemd with explicitly authorized lingering, and opted-in root system scope with boot startup. Verify restart, SIGTERM and independent updater recovery on the intended host.
- [ ] Verify protocol-compatible version skew and rejection of unsupported protocol/state generations.
- [ ] Verify sync runs as the intended account, Linux root companion scope requires explicit opt-in, and logs contain no credentials, request bodies or local-only contents. Retain path/archive/ownership/CSRF/revocation regressions.
- [ ] Protect the production signing key, pin the matching public key, prepare one signed cross-platform catalog and document rotation/revocation.
- [ ] Configure dashboard/release HTTPS origins, certificate renewal, trusted proxies, upload limits, VPN/firewall policy and protected server roots.
- [ ] Verify encrypted backup retention, disk headroom for staging/quarantines/releases and an operator able to execute recovery.
- [ ] Complete a synthetic two-device pilot, record actual desired/stored/applied revisions, then approve publication and enrollment separately.

Preparation workflows create artifacts only. Publishing a release, production deployment, merging the PR and enrolling personal devices require explicit authorization.
