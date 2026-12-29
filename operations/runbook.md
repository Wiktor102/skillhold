# Skillhold operations

This runbook covers a single-owner server and enrolled personal computers. A successful save records a server revision. Delivery requires each computer to report its stored revision and each coding-agent target to report its applied revision. An offline computer has not applied a new revision.

## Before rollout

Start with fresh server configuration and data roots. This release has no upgrade path from a server with editable library folders. Preserve any previous installation separately. The dashboard works without pairing. Install and pair a companion wherever you want local files or coding-agent access, including on the server host.

Use Linux x64 for the server and Linux x64 or Windows x64 for clients. Windows clients require PowerShell 7.4 or newer for installation. ARM64 packages are unavailable. Windows agent and tray tasks run in the enrolled user's interactive session; synchronization while fully logged out is unsupported. Linux user-scope logout survival requires a functioning user systemd manager and explicitly authorized lingering. A companion explicitly installed as root with `--allow-root` uses root-owned system services and boot startup.

Complete the [release checklist](release-checklist.md). Native Windows toasts, quiet settings, activation, session recovery, locked-file replacement and real Linux systemd recovery require host acceptance. CI process tests do not demonstrate those behaviors. Keep the server and clients stopped during storage restore. Run synchronization as the account owning the coding agents' personal skills. Linux root companions require explicit `--allow-root`; server installation remains unprivileged and Windows LocalSystem sync remains unsupported.

Prepare an operator-controlled HTTPS dashboard origin, trusted certificate or reverse proxy, HTTPS release origin and protected RSA signing key of at least 3072 bits. Keep private keys outside Git and artifacts. Record the public-key fingerprint through a trusted channel. Package preparation embeds that public key in installers; the client maintains its own pin and does not adopt keys from a server command.

The [server configuration](../docs/server-configuration.md) documents `AllowedHosts`, trusted proxy addresses and credential lifetime. Restrict Kestrel to a private interface when a proxy terminates TLS. Expose only HTTPS to devices, including over a VPN. Preserve WebSocket upgrades on both `/hubs/device-events` and `/hubs/dashboard`. Allow configured upload sizes, including base64 overhead. Never log authorization headers, cookies, CSRF tokens or request bodies.

## Prepare artifacts

From a clean checkout of the reviewed commit, run the pinned toolchain:

```sh
pnpm restore
pnpm build
pnpm test
pnpm lint
pnpm format:check
pnpm test:scripts
pnpm api:check
pnpm contracts:check
python3 -m unittest discover -s tests/operations -p 'test_*.py'
python3 tests/end-to-end/two-device-sync-check.py
python3 tests/end-to-end/server-backup-restore-check.py
```

Node 26.12.1, pnpm 11.9.0 and .NET SDK 10.0.404 are pinned. Keep the installed pre-commit formatter enabled. Source, portable tests and API generation use `Skillhold.sln`; Windows native tray tooling runs separately. [Formatting rules](../docs/formatting.md) explain generated files and staged formatting.

On Windows, prepare all supported artifacts in one signed manifest:

```powershell
python scripts/package-release.py --platform windows --platform linux --output C:\release-staging\skillhold --public-key C:\secure\public.pem --private-key C:\secure\private.pem --windows-publisher $env:SKILLHOLD_WINDOWS_PUBLISHER --windows-certificate-thumbprint $env:SKILLHOLD_WINDOWS_CERTIFICATE_THUMBPRINT --windows-release-origin $env:SKILLHOLD_WINDOWS_RELEASE_ORIGIN
```

Provision the external Windows signing certificate with its private key in
`CurrentUser/My`, then set the exact publisher subject, public thumbprint and
approved HTTPS release origin above. The [Windows build guide](../install/windows/README.md)
documents native SDK and separate Development trust/sequence requirements.

The manual `Prepare signed release artifacts` workflow also prepares packages
without publishing. Production uses the protected `release-signing` environment
with separate RSA manifest keys and an external Windows code-signing PFX. The
[release checklist](release-checklist.md) lists the required secrets, variables,
trust chain and cleanup. Fixture mode uses temporary Development keys and an
explicit MSIX sequence for disposable tests. Do not place fixture artifacts on
a production trust channel.

For GitHub Releases and GHCR, follow [publishing and verifying releases](releasing.md). Its tags have a `v` prefix, which the update catalog and private mirrors omit.

For a private HTTPS mirror, store the exact `release.json`, `release.sig` and all artifacts together. For client update catalogs, host artifacts at `RELEASE_ORIGIN/VERSION/FILENAME`; copy the same manifest and signature into `Skillhold__Updates__CatalogRoot/VERSION`. Installer bootstrap also needs a catalog at the origin root or an explicitly selected version. Never merge manifests generated independently for different platforms. Archive hashes alone do not authenticate releases. See [release trust](../install/trust/README.md).

## First rollout

For Docker, set up the server with the [Compose hosting guide](docker-hosting.md) and keep the [backup and upgrade steps](docker-maintenance.md) at hand, then continue with the pilot client below. For native hosting, install the server as a dedicated unprivileged operator user. These deliberately unusable example origins must be replaced with yours. Save the HTTPS-hosted installer before running it so lifecycle commands remain available:

```sh
curl -fsSL 'https://releases.example.invalid/skillhold/install.sh' -o ./skillhold-install.sh
sh ./skillhold-install.sh install --mode server \
  --origin 'https://releases.example.invalid/skillhold' \
  --https-url 'https://dashboard.example.invalid:8443' \
  --tls-pfx /secure/skillhold-server.pfx \
  --bootstrap-secret-file /secure/skillhold-bootstrap.txt
```

The private bootstrap-secret file must contain at least 32 bytes of high-entropy secret data. Native TLS bootstrap takes a PKCS#12 certificate. A reverse-proxy deployment needs the separate trusted-forwarding configuration; do not switch production to Development to bypass HTTPS. Default server config is `$XDG_CONFIG_HOME/skillhold-server`, data is `$XDG_DATA_HOME/skillhold-server`, and the unit is `skillhold-server.service` with home-directory fallbacks. Verify HTTPS bootstrap and owner setup from the dashboard. Remove `Authority__BootstrapSecret` from protected `server.env` after setup, then restart the owned server unit.

Install one disposable pilot client under its intended user account:

```sh
curl -fsSL 'https://releases.example.invalid/skillhold/install.sh' -o ./skillhold-install.sh
sh ./skillhold-install.sh install --origin 'https://releases.example.invalid/skillhold' \
  --pair --server 'https://dashboard.example.invalid'
```

On Windows, open **Devices > Add device > Windows** and follow the screens. A first install sets up the certificate before the download. Then start Skillhold from the Start menu.

If root is the Linux account running the coding agents, add `--allow-root` to
the companion install command. Keep `HOME` set to the intended root home and
set discovery overrides before installation. The installer records them and
uses `User=root`, explicit `HOME`, and `multi-user.target` in both system units.
Use the retained `app/bin/skillhold-install` for later operations so another
shell's environment cannot redirect the installation. Root opt-in does not
relax HTTPS, signing or pairing approval.

Approve the displayed pairing code in Devices only after checking the intended computer. Commands contain no owner password or bearer credential. Verify current heartbeat, the `.agents/skills` destination, desired revision and actual applied revision. Use one synthetic skill with supporting text and binary bytes for the pilot. Edit it in the browser and in its installed folder under `~/.agents/skills`; verify bytes on a second enrolled pilot before enabling actual skills. Test an offline edit made while the companion is stopped, conflict recovery, restoring a deleted folder, and a dashboard deletion while an edit is unsent. Confirm a personal skill with the same name is preserved. Complete native lifecycle and update checks before extending rollout.

## Paths, scopes and normal use

Linux client config follows `$XDG_CONFIG_HOME/skillhold` and data follows `$XDG_DATA_HOME/skillhold`; defaults are `~/.config/skillhold` and `~/.local/share/skillhold`. Installed state is under the data root. Windows uses `%LOCALAPPDATA%\Skillhold`, including config, local-only content, sync state and tray settings. Shared skills live only in `.agents/skills` under the companion user's home. Credentials use owner-only Unix files or current-user Windows DPAPI. Moving a Windows credential to another account is unsupported.

Set `--config-root`, `--data-root` and installer `--install-root` or Windows `-DataRoot` and `-InstallRoot` when using custom roots. `targets.json` beside `device.json` supplies target home/environment/path overrides. Overrides must correspond to separately verified coding-agent discovery paths. Restart the agent after changing them. [Deployment notes](../docs/agent-deployment.md) and the [adapter matrix](../docs/implementation/adapter-capabilities.md) explain shared roots and native reload limits.

Shared skills have stable IDs, immutable complete-folder revisions and revisioned deletion tombstones. Rename keeps identity. Disable removes the owned deployment without deleting library content. Existing matching names never imply ownership. An imported original can remain discoverable; a coupled status explains why a checkbox cannot independently disable it.

Machine-local inventory uploads metadata. Read/edit requests explicitly relay to the online owning computer, without durable content storage on the server. Import preserves the original. Promotion deliberately creates a new shared identity. Local-only folders and device backups must remain separate from shared-server backups. Arbitrary project directories and native plugin registries are outside discovery.

## Conflicts and retained edits

Stop repeated editing when a conflict appears. Inspect the canonical and incoming complete versions. Keep canonical, use incoming or keep both from the dashboard against the current revision. A concurrent change requires refreshing the comparison before resolving again. Unsaved browser buffers remain through remote changes and session expiry; shared drafts use per-tab IndexedDB, subject to browser storage availability. Local-only drafts stay in memory.

Preserve the entire client config/data/state roots before troubleshooting. The durable outbox contains pending immutable snapshots and their bases. Do not delete its database, reset a cursor, replace `device.json` by hand or remove conflict rows to clear a status. Copied deployment changes use their applied base; a later canonical revision must not silently replace modified bytes.

Clients retain displaced working folders, previous local revisions and deployment copies outside discovery roots. Late writes through open handles may be reachable only there. There is no automatic safe expiry. Inspect and export useful bytes before intentional cleanup. Monitor disk use and leave room for complete revision staging, updater packages and retained releases.

## Notifications and status

Each active Windows tray receives grouped external shared changes and unresolved conflicts/failures through a current-user named pipe. Returning trays request a catch-up summary and acknowledge only accepted notifications. Shared-change preferences do not silence conflict/failure alerts. Quiet settings and actual notification acceptance are Windows behavior and need desktop validation. Closing the tray leaves its background agent running. No tray is provided for headless Linux.

Applied indicates verified disk deployment. It does not prove that an already running coding agent reloaded instructions. Pending means the desired selection has not been acknowledged. Offline means the server cannot infer current application. Failed and conflict states retain the actual error and revision; save success is not delivery success.

## Client updates and recovery

Open **Updates** to see the running server version and the last version reported by each paired device. Compare them with [published releases](https://github.com/Wiktor102/skillhold/releases). Expand **Server · Docker Compose** for the [backup and upgrade procedure](docker-maintenance.md). Save the instructions before stopping the server.

For manual device upgrades, use the original account and installation paths. On Windows, open the newer signed MSIX and choose **Update**, then launch Skillhold. On Linux, if Devices offers no update, download the chosen release’s packaged `install.sh` outside the installation directory. Follow **Updates → Linux · systemd** to uninstall and reinstall with the same options. This preserves pairing, settings and data. For root installations use `--allow-root` and check `systemctl status skillhold-agent`. For per-user installations check `systemctl --user status skillhold-agent`. After reconnecting, confirm the new version in **Updates**.

For GitHub, [import approved versions](releasing.md#offer-an-update-to-existing-devices). For private origins, configure the server catalog, public key and release origin as described in [client updates](../docs/implementation/client-updates.md). In **Devices**, use **Update N devices** for all eligible devices or **Update to** on one row. **Choose version** lets you select a release and a subset of devices. Offline devices wait. Cancel is available only before claim. For clients without the update health protocol, reinstall through the original installer and preserve configuration and data before using dashboard jobs.

The independent helper verifies, stages, stops the owned lifecycle, switches versioned binaries and checks actual process/version health. Failed health restores the recorded previous installation. Identity, local-only content, outbox, notification journal and tray preferences remain in their original roots. Keep previous binaries until recovery has been verified. A pending or unreadable update journal blocks uninstall and helper replacement; keep recovery registration intact.

For a stuck job, record job ID, checkpoint and fixed diagnostic code. Check release TLS/pin, available disk, retained previous version and user lifecycle registration. Restart the owned updater registration to resume its journal. Do not delete the journal or manually claim healthy. After three failed rollback attempts, recover with operator inspection of both retained versions and durable state. No job may supply an arbitrary command or download URL.

Protocol range 1 to 1 controls sync compatibility, independently of product version. Unsupported protocol clients fail before enrollment or sync. Update jobs additionally require the installed remote-update capability, pinned origin/key, OS/architecture and reversible state generation 1. A protocol-compatible older client may continue syncing without being eligible for dashboard replacement. Never advertise a protocol before its implementation is available.

## Backup and restore

Use the repository's offline backup tool with Python 3.12 or newer. Stop the server and prevent restart for the entire operation. Its `--server-stopped` flag is an operator assertion, not a service stopper. Linux inspects readable descriptors for the same effective user and checks before/after inventories for observed races. Protected same-user processes can deny descriptor access; the tool warns about incomplete visibility and continues scanning accessible descriptors. Other users and hidden process namespaces also remain outside that check. Process inspection cannot prove downtime or make a running-server backup safe.

Back up the configured SQLite database and complete revision store together, including staging and any legacy journals. New revisions use durable files followed by a SQLite commit; startup discards leftover staging directories and ignores legacy revision-store journals and `state.json`. To roll back to a server that requires revision-store journals, restore a matching database and store backup from before this change. Use backup format 2 with this release. SQLite's backup API folds committed WAL into the copied database. The tool checks database integrity and hashes every regular file. It rejects links and special files and restores only into a new destination. Back up protected server configuration, TLS material and signing configuration separately under equivalent access controls; these are not inside the bundle.

```sh
systemctl --user stop skillhold-server.service
python3 scripts/server-backup.py backup --server-stopped \
  --database /srv/skillhold/data/authority.sqlite3 \
  --store /srv/skillhold/data/library-store \
  --destination /secure/backups/skillhold-2026-10-10
python3 scripts/server-backup.py verify --bundle /secure/backups/skillhold-2026-10-10
systemctl --user start skillhold-server.service
```

Encrypt bundles at rest and restrict access. They contain skill bytes, account verifiers, session hashes and device credential hashes. Checksums detect corruption, not malicious replacement by someone able to rewrite the manifest. Keep a trusted copy or authenticate the bundle independently. On Unix the tool creates private directories/files and preserves executable metadata; on Windows place bundles and restored roots under an ACL restricted to the server account.

Restore while all existing agents are stopped and the old server cannot restart:

```sh
python3 scripts/server-backup.py restore \
  --bundle /secure/backups/skillhold-2026-10-10 \
  --destination /srv/skillhold-restored
```

Set `Authority__DatabasePath` to `/srv/skillhold-restored/authority.sqlite3` and `Library__StoreRoot` to `/srv/skillhold-restored/library-store`. Start the compatible server under its original unprivileged account and HTTPS authority. Sign in anew, check history, conflicts, tombstones and exact file bytes before allowing any client to run. Never run old and restored servers against one storage root. Restored migrations must be supported by the selected binary; rollback after a new server schema can require a pre-upgrade bundle.

A historical restore can lower the server's durable cursor. Existing clients only advance their cursor and cannot infer that history was rolled back. The bundle also restores authority to its snapshot time, including credentials revoked later. Before reconnect, revoke restored old device enrollments and clear restored browser sessions with the server stopped using the controlled maintenance procedure below. Preserve each old client's config/data unchanged, export pending/shared/local-only/retained edits to private storage, then enroll into fresh config/data roots. Reimport intended recovered shared edits explicitly and restore selections. Do not attach a new credential to an old database or discard old roots before comparing bytes. Revoked or rotated credentials missing from the snapshot require re-pairing; copying credential files is not a full resync.

With the restored server stopped, invalidate old browser sessions through SQLite before starting it:

```sh
python3 - /srv/skillhold-restored/authority.sqlite3 <<'PY'
import sqlite3, sys
with sqlite3.connect(sys.argv[1]) as connection:
    connection.execute('DELETE FROM browser_sessions')
    connection.execute('DELETE FROM pending_pairings')
PY
```

Check the actual restored schema before running maintenance SQL; the session table name is documented by the committed migrations. Use Devices after a fresh owner login to revoke restored device enrollments. Keep all clients paused until revocation completes. If any restored enrollment belonged to a compromised device, isolate the restored endpoint from device traffic during this step. Queued/claimed update records also rewind to the snapshot; inspect them before reenrolling. Never replay an old update job against a new installation blindly.

## Server replacement and uninstall

Dashboard updates replace device clients only. Keep the signed package, configuration and a verified offline backup together. Restore only with a compatible server build. Use fresh roots for a new installation and follow the historical-restore procedure when rolling back.

On Linux, uninstall through the original owned installer: `sh ./skillhold-install.sh uninstall` with the same mode and custom roots. On Windows, uninstall Skillhold in Windows Settings. Uninstall preserves config, credentials and skills by default and refuses pending update recovery. Modified owned copies and unrelated files remain. Credential revocation is a separate dashboard action. Inspect retained content before deleting data manually.

For diagnostics, use the installed agent's `status` and `diagnostics` with its config/data roots, the server version in Settings and the owned service/task status. Keep diagnostic output metadata-only. Share error codes, operation/revision IDs and platform information, never credential/config files, skill bodies or full sensitive HTTP logs.
