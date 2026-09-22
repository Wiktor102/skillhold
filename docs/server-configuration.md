# Server configuration

SkillSync stores owner sessions, pairing requests, device credentials and audit events in SQLite. The default database path is `apps/server/data/authority.sqlite3` when the server runs from the repository. Set `Authority__DatabasePath` to an absolute path for a hosted installation. Before each pending schema migration, the server writes a consistent SQLite backup into a `backups` directory beside the database. It retains the five newest migration backups. On Unix, the server sets the database, journal and backup files to owner read/write and their directories to owner-only access.

## First account setup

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

The checked-in development configuration permits an insecure session cookie only when ASP.NET runs in the `Development` environment. The root `pnpm dev` command binds Vite and Kestrel to loopback. `Authority__AllowInsecureCookies=true` is rejected outside development.

Example reverse-proxy requirements:

- send requests to Kestrel over a private or loopback connection;
- set `X-Forwarded-Proto` to `https`;
- preserve WebSocket upgrades for `/hubs/device-events`;
- set request-body and connection limits appropriate for authentication and heartbeat traffic;
- do not log `Cookie`, `Authorization`, `X-CSRF-Token` or request bodies.

## Credential lifetime and rotation

Browser sessions expire after eight hours by default. Device credentials expire after 90 days. Change these with `Authority__SessionHours` and `Authority__DeviceCredentialDays`. A device can rotate only its own credential. Rotation invalidates the old credential and closes connections authenticated with it. Owner revocation invalidates every credential and live connection for that device.

Pairing requests expire after ten minutes by default. The short display code helps the owner identify a request, but the requesting process must also retain its one-time high-entropy pending secret. Approval does not expose a device credential to the browser.
