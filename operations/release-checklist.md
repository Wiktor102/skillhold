# Release checklist

Record the candidate commit, platform, command and evidence for each gate. Check a gate only after executing it. Record results for this build even when an earlier build passed.

- [ ] Pin a reviewed commit and unique release version; verify the PR diff and generated API/event contracts.
- [ ] Pass locked restore, build, full web/.NET tests, lint, formatting, real formatting-hook regressions and dependency vulnerability queries.
- [ ] Pass real two-client process acceptance on Linux x64 and Windows x64, including offline edits, conflicts, tombstones, selection ownership, local-only isolation and restart.
- [ ] Pass browser desktop/narrow dark layouts, keyboard focus, modal containment, remote dirty-buffer retention and session-expiry recovery against real APIs.
- [ ] Pass fresh signed HTTPS client/server installation, pairing, reinstall, repair and preserved-data uninstall in disposable roots.
- [ ] Pass signed replacement, rollback, interruption and reconnect with preserved credentials, pending outbox bytes and local-only content.
- [ ] Verify fresh-server restore of a consistent SQLite/file bundle, hashes, history/conflicts/tombstones and the historical-restore reconnect procedure.
- [ ] Pass the Windows App SDK build and signed MSIX acceptance. Separately test real desktop notifications on every enrolled Windows pilot, catch-up, quiet settings, cold activation, logon/session restart and locked-file updater recovery.
- [ ] Test Linux user systemd with explicitly authorized lingering, and opted-in root system scope with boot startup. Verify restart, SIGTERM and independent updater recovery on the intended host.
- [ ] Verify protocol-compatible version skew and rejection of unsupported protocol/state generations.
- [ ] Verify sync runs as the intended account, Linux root companion scope requires explicit opt-in, and logs contain no credentials, request bodies or local-only contents. Retain path/archive/ownership/CSRF/revocation regressions.
- [ ] Protect the production signing key, pin the matching public key, prepare one signed cross-platform catalog and document rotation/revocation.
- [ ] Configure dashboard/release HTTPS origins, certificate renewal, trusted proxies, upload limits, VPN/firewall policy and protected server roots.
- [ ] Verify encrypted backup retention, disk headroom for staging/quarantines/releases and an operator able to execute recovery.
- [ ] Complete a synthetic two-device pilot, record actual desired/stored/applied revisions, then approve publication and enrollment separately.

## Native and hosting checks

- [ ] Install the published candidate on a clean Windows 11 VM without the App Runtime and on Linux with systemd. Pair both through the HTTPS proxy and sync through credential renewal. Restore an encrypted backup on a fresh host.
- [ ] Follow the [Windows acceptance guide](../docs/implementation/windows-acceptance.md). Check pairing denial and expiry, credential recovery, startup policy, second-user isolation, filesystem permissions, junctions and recovery after interruption. Retry a rejected update with a pending edit and verify it uploads once.
- [ ] Check the dashboard and Windows app with keyboard navigation, high contrast and scaling. Test Narrator, Explorer restarts and shutdown on Windows.
- [ ] Check Linux logout with and without lingering, root service startup after reboot and recovery after an interrupted service update.

## Preparation

Preparation workflows create artifacts only. Publishing a release, production deployment, merging the PR and enrolling personal devices require explicit authorization.

The manual `prepare-release.yml` workflow uses an elevated disposable Windows
runner and uploads only `skillhold-prepared`. Fixture mode creates a temporary
Development MSIX certificate in `CurrentUser/My`, exports only its public `.cer`
and trusts it in `LocalMachine/TrustedPeople` for SignTool verification. It removes
the trust entry, certificate/private key and temporary signing directory on exit.
It does not install a package. Choose an explicit fixture development sequence in
`1..9999`; increase it when comparing upgrade builds of the same product version.
Fixture certificates change between runs, so those artifacts are disposable and
are not a shared development distribution channel.

Production preparation requires approval of the protected `release-signing`
environment and these configured values:

- `SKILLHOLD_RELEASE_PRIVATE_KEY_PEM` secret and matching
  `SKILLHOLD_RELEASE_PUBLIC_KEY_PEM` variable for the RSA release manifest.
- `SKILLHOLD_WINDOWS_SIGNING_PFX_BASE64` and
  `SKILLHOLD_WINDOWS_SIGNING_PFX_PASSWORD` secrets for an approved,
  password-protected code-signing PFX containing exactly one private signing key.
  It must match the `SKILLHOLD_WINDOWS_CERT_SHA256` variable. It may be self-signed; see
  the [publishing guide](releasing.md).
- `SKILLHOLD_WINDOWS_PUBLISHER` variable with the certificate's exact subject,
  starting with `CN=` and excluding `Development`.

The PFX imports into `CurrentUser/My` without requesting exportable keys. Native
MSIX signing and RSA manifest signing are separate requirements. Private material
stays outside the artifact directory and is removed in `finally`; do not enable
PowerShell tracing or print signing environment variables. Configure environment
reviewers and restrict eligible branches before enabling Production preparation.
Preparation never publishes assets or grants release-write permissions.

## Public release

Follow the [publishing guide](releasing.md). Record for each version:

- [ ] Tag, source commit and workflow run.
- [ ] `scripts/verify-release.py` passed on the published files.
- [ ] Image digest, and that its version matches the release.
- [ ] Results of trying the candidate on Windows 11, on Linux with systemd and behind HTTPS.
- [ ] **Add device** downloads the version the server is running, without a local catalog.
- [ ] Remaining gates above, and who approved the stable version.
