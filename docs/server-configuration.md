# Server configuration

## First account setup

Set a high-entropy bootstrap secret in the server process environment before the first start:

```sh
export Authority__BootstrapSecret="$(openssl rand -base64 32)"
```

Open the web console from the server's configured origin and enter that secret with the owner password. The setup request works only while no owner row exists. A second request cannot replace the account. Remove `Authority__BootstrapSecret` from the service environment after setup and restart the process.

The server has no default password or bootstrap secret. If the secret is absent before initial setup, the setup form stays disabled at the API boundary. Do not put the secret in a URL, installer command history or committed configuration file.

Configured bootstrap secrets shorter than 32 UTF-8 bytes stop server startup. The example above produces 32 random bytes before Base64 encoding.

With Docker Compose, the [hosting guide](../operations/docker-hosting.md) stores this secret in `.env`, where it can stay after setup.

For local setup with `pnpm dev`, use the bootstrap-secret file printed by the launcher. See the [development guide](development.md).

## Database

Skillhold stores owner sessions, pairing requests, device credentials, library metadata and audit events in SQLite. The default database path is `apps/server/data/authority.sqlite3` when the server runs from the repository. Set `Authority__DatabasePath` to an absolute path for a hosted installation. Before each pending schema migration, the server writes a consistent SQLite backup into a `backups` directory beside the database. It retains the five newest migration backups. On Unix, the server sets the database, journal and backup files to owner read/write and their directories to owner-only access.

## Library storage

Use a fresh server data directory for this release. There is no migration from servers with editable library folders, and the server refuses to start on their data. Keep those installations and their backups separate.

The dashboard can create, edit, import and export skills without a paired computer. For local editing or coding-agent access, pair the companion on each computer, including the server host. Edit the installed folder under `~/.agents/skills`.

Skillhold stores immutable revisions in `Library__StoreRoot` (default `apps/server/data/library-store` in the repository). Keep that directory private and set an absolute path for hosted installations. [Back up and restore](../operations/runbook.md) the complete store, including staging and any legacy journal files, together with the SQLite database. SQLite alone contains no skill bytes. New revisions are flushed and renamed before SQLite commits their metadata. Startup removes leftover staging directories and ignores legacy `journal/` and `state.json`; missing or damaged revisions fail when read rather than blocking startup.

Each revision accepts at most 2,000 files, 16 MiB per file and 64 MiB total by default. Configure `Library__MaximumFileCount`, `Library__MaximumFileBytes` and `Library__MaximumTotalBytes` to change those limits. The server also raises Kestrel's request-body limit enough to carry the configured bytes as base64 JSON. A reverse proxy must allow the same request size.

ZIP imports reject traversal, absolute and device paths, alternate data streams, unsafe Windows names, symlinks, unsupported file types, case or Unicode collisions and oversized content before publication. ZIP export preserves raw bytes and Unix executable metadata. Skill files are data. The server does not run imported scripts.

To import an existing folder, upload a ZIP in the dashboard or share the folder from a paired computer. The server never reads a folder path supplied by a dashboard user.

## HTTPS and proxies

Use HTTPS for every non-development deployment. Either configure Kestrel with a certificate or terminate TLS at an existing reverse proxy. The default cookie is `Secure`, `HttpOnly` and `SameSite=Strict`.

Outside the `Development` environment, the server rejects direct HTTP requests instead of redirecting credentials. With TLS termination at a proxy, add that proxy to `Authority__KnownProxies` so ASP.NET accepts its `X-Forwarded-Proto: https` value before applying this check.

Set ASP.NET Core `AllowedHosts` to the hostname people open in the browser, or to several separated by semicolons. The server refuses requests for any other name, so the proxy must pass on the original `Host` header. With Docker Compose, set `SKILLHOLD_ALLOWED_HOST` instead. The checked-in value permits only `localhost` and `127.0.0.1` so an unconfigured server does not accept arbitrary host headers.

Forwarded headers are ignored unless each proxy address appears in `Authority__KnownProxies`. Configure the array with indexed environment keys such as `Authority__KnownProxies__0=10.0.0.10`. Do not trust an entire subnet unless the reverse proxy address cannot be made stable. The proxy must replace, rather than append untrusted client values for, `X-Forwarded-For` and `X-Forwarded-Proto`.

The checked-in development configuration permits an insecure session cookie only when ASP.NET runs in the `Development` environment. The root `pnpm dev` command binds Vite to all interfaces on port 5173 and Kestrel to loopback on port 5050. Access the dashboard and API through `http://<server-ip>:5173`; Vite forwards API and hub requests and rewrites their host header to the configured backend. `Authority__AllowInsecureCookies=true` is rejected outside development.

Example reverse-proxy requirements:

- send requests to Kestrel over a private or loopback connection;
- set `X-Forwarded-Proto` to `https`;
- preserve WebSocket upgrades for `/hubs/device-events` and `/hubs/dashboard`;
- set request-body and connection limits for the configured library revision size;
- do not log `Cookie`, `Authorization`, `X-CSRF-Token`, `X-Skillhold-Recovery-Credential` or request bodies.

### Proxies with Docker Compose

The [Compose deployment](../operations/docker-hosting.md) trusts a proxy running on the Docker host. If yours runs elsewhere, change these settings in `.env` and run `docker compose up -d --wait`:

- **On another machine.** Set `SKILLHOLD_BIND` to the Docker host's private address and `SKILLHOLD_PROXY_IP` to the proxy's address. Traffic between them is unencrypted and Docker's published ports bypass `ufw`, so use a private network.
- **In a container.** Attach it to the server's Compose network, `skillhold_default` if you followed the guide, with the fixed address `172.31.240.2`. Set `SKILLHOLD_PROXY_IP` to that address and forward to `http://server:8080`.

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
