# Stage 06: installation, background lifecycle and notifications

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/05.md. Verify dependency commits.

## Outcome

One-command hosted scripts install/pair clients, lifecycle works without an open dashboard, and every active Windows tray session receives appropriate native notifications.

## Work

- Produce self-contained Windows x64/Linux x64 artifacts with consistent version metadata and package layout. Unsupported architectures fail clearly.
- Implement signed artifact/manifest format and verification primitives now; stage 07 reuses them. Development signing fixtures cannot masquerade as production trust.
- Implement hosted install.ps1 and install.sh from a configurable trusted HTTPS origin. Detect platform, verify release, install idempotently, preserve identity/settings and guide pairing without secrets in URLs/history.
- Windows: enrolled-user background service supervised independently of tray, login/start/recovery registration, no password prompts for storing OS credentials. Use Task Scheduler configuration with documented tested behavior. Tray starts in the interactive session.
- Linux: user systemd unit, restart behavior, graceful shutdown, config/log paths, optional authorized lingering. Explain when elevation is needed; do not perform it silently.
- Provide status, diagnostics, uninstall and repair operations. Uninstall preserves skill data by default and removes only app-owned links safely. Keep credential revocation explicit.
- Build WinForms tray with status, Open dashboard, notification preference and quit-tray behavior. Quitting tray does not stop sync.
- Use Windows App SDK local notifications. Deliver relevant external shared-change/conflict/failure events on every Windows client, regardless of source machine. Respect OS settings.
- Secure IPC between the tray and background service with user ACLs or a narrow credential. Deduplicate/group events, acknowledge per-device delivery and suppress stale routine success floods after reconnect.
- Add dashboard instructions showing install command and device pairing status. Commands never embed an owner password or long-lived bearer credential.
- Add an explicit Linux server-install mode to the hosted bootstrap, with native service registration, controlled initial account setup and required configuration inputs. Document TLS/backup separately; do not invent a domain or disable HTTPS to make setup look complete. The server's own personal skills need a normal client.
- Do not automatically publish release assets or enroll real computers.

## Delegation

Workers: Windows tray/lifecycle, Linux lifecycle/bootstrap, artifact verification/common installer tests. Coordinator owns package manifest/signature contracts and tests cross-platform upgrade preservation. A reviewer checks user identity/permissions and credential exposure.

## Acceptance

In disposable user roots or VMs: fresh install, repeat install, pair, restart background service, restart session where possible, repair and uninstall. Identity survives reinstall. Data/unmanaged folders survive uninstall.

Verify actual Windows native toast and activation if interactive access exists; otherwise clearly leave that check unverified. Test two tray clients receiving the same external event once, dropped/replayed events, inactive tray recovery, quiet settings and failure grouping. A returning tray must receive one durable catch-up summary and unresolved failures/conflicts without a flood of old success messages.

Linux lifecycle and lingering checks require a real systemd-capable environment, not merely a mocked unit file. Record what ran.

## Finish

PR/handoffs/06.md include installer examples with placeholder origin, lifecycle matrix, artifact trust setup, native test evidence and production signing/hosting prerequisites. Do not promise fully logged-out Windows sync unless tested and supported.
