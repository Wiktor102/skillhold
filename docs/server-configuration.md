# Server configuration

Skillhold stores owner sessions, pairing requests, device credentials, library metadata and audit events in SQLite. The default database path is `apps/server/data/authority.sqlite3` when the server runs from the repository. Set `Authority__DatabasePath` to an absolute path for a hosted installation. Before each pending schema migration, the server writes a consistent SQLite backup into a `backups` directory beside the database. It retains the five newest migration backups. On Unix, the server sets the database, journal and backup files to owner read/write and their directories to owner-only access.

## Upgrading a Stage 02 installation

Skillhold opens the Stage 02 SQLite schema in place. Migration filenames, table names and stored identifiers stay unchanged, so the upgrade does not rewrite accounts, device credentials, skill IDs, revisions, operation replay records, conflicts or durable cursors. Keep the SQLite database and revision-store root together when upgrading or rolling back.

The production cookie is now `__Host-skillhold_session`; the development-only cookie is `skillhold_session`. The server accepts the old Stage 02 cookie for the remainder of its existing session lifetime, while every new login issues only the Skillhold cookie. Logout expires both names. This narrow fallback can be removed after the maximum pre-upgrade session lifetime has elapsed. The upgrade does not require account setup, another login or device pairing.

New snapshots use `.skillhold-manifest.json`, and atomic JSON writes use the `.skillhold-tmp-` prefix. The revision store reads existing `.skillsync-manifest.json` snapshots without rewriting their immutable bytes and can finish an interrupted Stage 02 publication from its old manifest. It also ignores abandoned `.skillsync-tmp-` files while rebuilding store state. Keep this legacy reader until every Stage 02 snapshot and interrupted journal has been removed through a future, explicit retention or export policy.

## Library storage

The server keeps immutable revision bytes in `Library__StoreRoot` and an editable canonical projection in `Library__CanonicalRoot`. Both default under `apps/server/data` for repository runs. Set absolute paths in hosted installations. Keep the revision store, its `journal` directory and SQLite database together in backup and restore procedures. A SQLite-only backup does not contain skill bytes.

When a library delete races an edit in the canonical projection, the server moves the folder into an owner-only sibling named `.<canonical-root-name>-delete-quarantine`. It records changed bytes as an incoming conflict revision while the tombstone stays canonical. Include this quarantine directory in backups and inspect it before deleting retained copies. Even matching folders remain there because an editor may still hold an open handle after the move.

Owner revisions also move the previous projected folder into the owner-only sibling `.<canonical-root-name>-projection-quarantine`. A write through a file handle held across the move can arrive after the server checks the folder hash. The server retains these folders, including rejected and rolled-back projections, so those late bytes remain available for inspection and recovery. Include this directory in backups. Inspect retained folders before manual cleanup; the server does not prune them automatically, so they can consume disk space over time.

Each revision accepts at most 2,000 files, 16 MiB per file and 64 MiB total by default. Configure `Library__MaximumFileCount`, `Library__MaximumFileBytes` and `Library__MaximumTotalBytes` to change those limits. One full canonical scan is capped at four times the configured per-revision file count and total bytes, 8,000 files and 256 MiB by default. The server also raises Kestrel's request-body limit enough to carry the configured bytes as base64 JSON. A reverse proxy must allow the same request size.

ZIP imports reject traversal, absolute and device paths, alternate data streams, unsafe Windows names, symlinks, unsupported file types, case or Unicode collisions and oversized content before publication. ZIP export preserves raw bytes and Unix executable metadata. Skill files are data. The server does not run imported scripts.

Server-side folder import is disabled until at least one root is listed in `Library__ApprovedImportRoots`. Configure indexed entries such as `Library__ApprovedImportRoots__0=/srv/skills-import`. The requested folder must stay inside an approved root, and neither the root nor any traversed directory may be a symlink or reparse point. The API accepts an explicit path; it does not list or browse server directories.

The canonical watcher reconciles at startup and every 30 seconds by default. Set `Library__ReconcileSeconds` to change the interval. Invalid or unstable folders leave the last valid revision published. File watcher events only prompt a full scan, so a lost event is found by periodic reconciliation.

## First account setup

For local development, `pnpm dev` stores data and private bootstrap/signing material in `skillhold-dev/` under Git's common directory, reported by `git rev-parse --path-format=absolute --git-common-dir`. The launcher prints the shared state directory and its `bootstrap-secret` file path. Read that printed file locally for the dashboard setup form. Development storage defaults to `data/` within the shared directory, separate from the direct server-run defaults described above. Linked worktrees retain the same account, library and device pairing; build outputs remain checkout-local in ignored `.dev/`. Explicit environment settings override the secret and storage paths. See the [development guide](development.md) for adopting existing state.

Set a high-entropy bootstrap secret in the server process environment before the first start:

```sh
export Authority__BootstrapSecret="$(openssl rand -base64 32)"
```

Open the web console from the server's configured origin and enter that secret with the owner password. The setup request works only while no owner row exists. A second request cannot replace the account. Remove `Authority__BootstrapSecret` from the service environment after setup and restart the process.

The server has no default password or bootstrap secret. If the secret is absent before initial setup, the setup form stays disabled at the API boundary. Do not put the secret in a URL, installer command history or committed configuration file.

Configured bootstrap secrets shorter than 32 UTF-8 bytes stop server startup. The example above produces 32 random bytes before Base64 encoding.

## HTTPS and proxies

Use HTTPS for every non-development deployment. Either configure Kestrel with a certificate or terminate TLS at an existing reverse proxy. The default cookie is `Secure`, `HttpOnly` and `SameSite=Strict`.

Outside the `Development` environment, the server rejects direct HTTP requests instead of redirecting credentials. With TLS termination at a proxy, add that proxy to `Authority__KnownProxies` so ASP.NET accepts its `X-Forwarded-Proto: https` value before applying this check.

Set ASP.NET Core `AllowedHosts` to the public hostname. The checked-in value permits only `localhost` and `127.0.0.1` so an unconfigured server does not accept arbitrary host headers.

Forwarded headers are ignored unless each proxy address appears in `Authority__KnownProxies`. Configure the array with indexed environment keys such as `Authority__KnownProxies__0=10.0.0.10`. Do not trust an entire subnet unless the reverse proxy address cannot be made stable. The proxy must replace, rather than append untrusted client values for, `X-Forwarded-For` and `X-Forwarded-Proto`.

The checked-in development configuration permits an insecure session cookie only when ASP.NET runs in the `Development` environment. The root `pnpm dev` command binds Vite to all interfaces on port 5173 and Kestrel to loopback on port 5050. Access the dashboard and API through `http://<server-ip>:5173`; Vite forwards API and hub requests and rewrites their host header to the configured backend. `Authority__AllowInsecureCookies=true` is rejected outside development.

Example reverse-proxy requirements:

- send requests to Kestrel over a private or loopback connection;
- set `X-Forwarded-Proto` to `https`;
- preserve WebSocket upgrades for `/hubs/device-events`;
- set request-body and connection limits for the configured library revision size;
- do not log `Cookie`, `Authorization`, `X-CSRF-Token`, `X-Skillhold-Recovery-Credential` or request bodies.

## Credential lifetime and rotation

Browser sessions expire after eight hours by default. Device credentials expire after 90 days. Change these with `Authority__SessionHours` and `Authority__DeviceCredentialDays`. A device can rotate only its own credential. Rotation invalidates the old credential and closes connections authenticated with it. Owner revocation invalidates every credential and live connection for that device.

With an updated server and companion, the background service renews its credential during its regular heartbeat. Renewal starts seven days before expiry, or when the last third of the credential's lifetime begins if that window is shorter. The service stages the replacement in its protected enrollment file before contacting the server, so it can resume if the response is lost or the process exits. Devices in the dashboard shows the expiry date. The dashboard and Windows Status both warn when expiry is within seven days.

If a computer stays offline past expiry, recover it with the existing installation and data paths. Stop its background service, then run `skillhold-agent pair --recover` on that computer as the enrolled user. For a standard Linux user installation, stop and start `skillhold-agent.service` with `systemctl --user`. On a Windows MSIX installation, run the installed executable in PowerShell:

```powershell
$agent = Join-Path (Get-AppxPackage -Name Skillhold).InstallLocation 'Skillhold.Agent.exe'
& $agent pair --recover
```

Use `Skillhold.Development` for the Development MSIX. If the installation has custom roots, pass its original `--config-root` and `--data-root` options. Match the displayed code to the recovery request in **Devices**, approve it, and start sync again. On Windows, use **Start sync for this session** in Status. Recovery keeps the device ID, cursors and pending outbox intact. A revoked device cannot use this flow.

Pairing requests expire after ten minutes by default. The short display code helps the owner identify a request, but the requesting process must also retain its one-time high-entropy pending secret. Approval does not expose a device credential to the browser.
