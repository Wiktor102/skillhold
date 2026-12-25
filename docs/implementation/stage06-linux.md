# Stage 06 Linux installation and lifecycle

The Linux deliverable is `install/install.sh`. It is a POSIX-shell hosted
bootstrap and lifecycle helper for Linux x64. A release packaging job replaces
the exact token `__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__` with the production PEM
block and can replace `__SKILLHOLD_RELEASE_ORIGIN__` with the HTTPS release
origin. The installer never trusts a key downloaded from that origin. An
unpackaged copy therefore fails closed unless the caller supplies a pinned
local `--public-key` file.

## Trust and artifact layout

The installer fetches `release.json` and `release.sig` from the configured
origin. The signature is base64 ASCII and covers the exact bytes of
`release.json`. OpenSSL verifies RSA-PSS with SHA-256 and a 32-byte salt; RSA
keys smaller than 3072 bits are rejected. The manifest must contain:

```json
{
	"schemaVersion": 1,
	"version": "0.6.0",
	"publishedAt": "2026-10-04T00:00:00Z",
	"protocol": { "minimum": 1, "maximum": 1 },
	"trust": "production",
	"artifacts": [
		{
			"component": "client",
			"platform": "linux",
			"architecture": "x64",
			"fileName": "Skillhold.Agent-linux-x64.tar.gz",
			"sha256": "<64 lowercase hex characters>",
			"sizeBytes": 123
		}
	]
}
```

The artifact filename is a single safe path segment and must have the expected
Linux archive suffix. The selected client archive contains
`bin/Skillhold.Agent`; the server archive contains `bin/Skillhold.Server` and
the published web root. The selected byte count and SHA-256 are checked after
download. Development manifests are accepted only with both `--development`
and an explicit local `--public-key`; they are never accepted by an embedded
production pin alone.

The script uses HTTPS with certificate verification, follows up to five
HTTPS redirects, bounds manifest/signature/artifact downloads, and applies connect,
total, and low-speed timeouts. `--ca-file` is available for a test CA or a
site-specific trust bundle. There is no insecure download switch.

The default catalog is `ORIGIN/release.json` with artifacts beside it. An
explicit `--release-version 0.6.0` selects the pinned catalog and artifacts
under `ORIGIN/0.6.0/`; the version is validated as a safe semantic-version
path segment and must equal the signed manifest version.

## Client installation

The default client roots follow the same XDG values as
`BackgroundServicePaths`:

```text
config:  ${XDG_CONFIG_HOME:-$HOME/.config}/skillhold
data:    ${XDG_DATA_HOME:-$HOME/.local/share}/skillhold
state:   <data>/state
app:     <data>/app
unit:    ${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user/skillhold-agent.service
```

`--config-root`, `--data-root`, and `--install-root` make disposable or
relocated homes explicit. Releases are immutable directories under
`app/releases/<version>`, selected by the `app/current` symlink. A private
marker and a deterministic release-tree fingerprint prevent an existing
release with changed files from being adopted. A reinstall of the same
version reuses the verified release and rewrites only the owned unit. If a
different version is already active, the installer stops with an update
message; active-version switching belongs to the Stage 07 updater and is never
performed behind a running agent.

When the installer is executed from a saved `install.sh` file, it retains a
private copy at `app/bin/skillhold-install`; that copy can run lifecycle
commands without another download. A `curl | sh` invocation cannot recover
its source bytes, so it reports that limitation and the operator should save
the hosted script before later `status`, `repair`, or `uninstall` operations.

The unit runs the existing portable entry point with the stable command-line
surface:

```text
skillhold-agent run --config-root <config> --data-root <data>
skillhold-agent pair --server https://server.example
skillhold-agent status --config-root <config> --data-root <data>
skillhold-agent diagnostics --config-root <config> --data-root <data>
```

The installer prints a pairing instruction and does not put a pending secret,
device credential, or password in a URL or shell command. `install.sh pair
--server https://...` can run the existing interactive approval flow after an
install; `--pair --server ...` combines the two operations. The optional
`--allow-http` flag is intentionally restricted to an explicit local pairing
test and is never used for release downloads.

The client unit uses `Restart=on-failure`, a five-second backoff,
`KillSignal=SIGTERM`, a 30-second stop timeout, `NoNewPrivileges`, `PrivateTmp`,
and `UMask=0077`. Ordinary accounts use user systemd and `default.target`.
Registration reloads the manager and enables startup. A missing manager or
failed start is an installation failure with verified files retained for repair.
`--enable-linger` explicitly requests user logout survival through `loginctl`;
it never invokes sudo.

When root owns the coding agents' personal home, companion installation requires
explicit `--allow-root`. System scope uses `/etc/systemd/system`, `User=root`,
the recorded `HOME`, `PATH` and supported discovery environment, and
`multi-user.target`. Both agent and updater recovery use that scope. Override
unit placement with `--systemd-system-dir` only for an explicitly configured
system manager or a disposable mocked fixture. Root opt-in is independent of
release signing, development trust, HTTP and pairing approval. It does not
permit root server installation or lingering for root.

`--no-systemd` records foreground scope and registers no automatic startup.
Root without opt-in retains only the existing `--development --no-systemd`
disposable-fixture exception. Foreground commands must be launched and stopped
explicitly, and their process/session lifetime determines sync availability.

The private `install-context.json` in the application root records account,
home, paths, service scope and discovery environment. The retained helper reads
it from its own application root. A separate script needs `--install-root` for
a relocated installation. Conflicting overrides and unsafe context ownership
are rejected. Existing context-free installs retain explicit-root compatibility
until reinstalled. Enrollment, settings and pending edits stay outside binaries.

## Server bootstrap mode

Server setup is separate from client enrollment:

```sh
install.sh install --mode server \
  --origin https://releases.example.invalid/skillhold \
  --https-url https://skills.example.invalid:8443 \
  --tls-pfx /secure/skillhold-server.pfx \
  --bootstrap-secret-file /secure/skillhold-bootstrap.txt
```

The HTTPS URL is required for a fresh server install. Native Kestrel TLS uses
the supplied PKCS#12 file and optional `--tls-password-file`; the password is
read without printing it. A reverse proxy can be used instead, but its
forwarded-header and TLS configuration is a separate operator task described
in `docs/server-configuration.md`; this bootstrap does not silently disable
the server's production HTTPS check.

The initial owner secret is read from a private file or from
`--bootstrap-secret-stdin`. It must be at least 32 bytes, remains in the
owner-only `server.env` until account setup is complete, and is never printed.
After creating the account, remove `Authority__BootstrapSecret` from that file
and run `install.sh restart --mode server`. The server unit and storage are
separate from the ordinary client:

```text
config: ${XDG_CONFIG_HOME:-$HOME/.config}/skillhold-server
data:   ${XDG_DATA_HOME:-$HOME/.local/share}/skillhold-server
app:    <data>/app
unit:   ${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user/skillhold-server.service
```

The server database, immutable revision store, canonical projection, and
SQLite migration backups are under `<data>/data`. Back up the database and
revision store together, including the journal and quarantine directories;
restoring only SQLite loses immutable skill bytes. The server's own personal
skills still use a separately paired normal client with the client roots above.

## Lifecycle and uninstall matrix

| Operation          | Recorded systemd scope                             | Foreground scope                                 | Data effect                        |
| ------------------ | -------------------------------------------------- | ------------------------------------------------ | ---------------------------------- |
| install/reinstall  | reload, enable, start; fail if manager unavailable | register no automatic startup                    | preserves config/data/state/outbox |
| status             | includes scoped active state                       | reports foreground startup                       | read-only                          |
| diagnostics        | checks owned unit and agent/server config          | checks files only                                | read-only                          |
| repair             | restores owned lifecycle registration              | retains foreground scope                         | preserves data                     |
| start/stop/restart | invokes recorded user or system manager            | actionable failure; control the process directly | no file deletion                   |
| uninstall          | disables/removes exact owned units                 | removes owned application files                  | preserves skills and config        |

Uninstall never recursively scans arbitrary project folders. It reads the
agent's deployment registry under `<data>/state/deployments/deployments.json`; an exact
owned symlink is removed only when its target still matches. An owned copy is
removed only when its `.skillhold/deployment.json` marker and file fingerprint
match the registry. Modified copies, unexpected links, malformed registries,
and paths through symbolic-link ancestors are retained with an explanation.
The application root is treated the same way: the active link and each
version directory are removed only after their private ownership marker,
manifest hash, and release-tree fingerprint verify. A changed release,
unknown version directory, unsafe active link, or foreign marked unit stays
on disk for inspection.

## Validation limits

`tests/install/test-install.sh` exercises a disposable HTTPS origin, temporary
homes and mocked lifecycle commands. Coverage includes trust refusal, root
opt-in, account/home context, user/system/foreground units, development refresh,
repair, update ownership and uninstall preservation. These checks do not prove
native systemd startup. Real user lingering/logout and root system boot/reboot,
SIGTERM and updater recovery require an isolated VM or intended host acceptance.
No live service or personal skill folder is changed by the fixtures.

Production prerequisites remain operational: a protected RSA private signing
key, a published HTTPS origin serving exact signed bytes, certificate and
backup policy, and a documented key rotation/revocation procedure. Test keys
and local CA files belong only to disposable fixtures.
