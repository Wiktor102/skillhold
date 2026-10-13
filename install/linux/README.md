# Skillhold Linux bootstrap

`../install.sh` is the hosted Linux entry point. Release packaging replaces
`__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__` with the pinned production RSA public
key and may replace `__SKILLHOLD_RELEASE_ORIGIN__` with the HTTPS release
origin. A source checkout with neither value configured refuses to install.

The script supports Linux x64 only. It downloads `release.json` and the
base64 `release.sig`, verifies the exact manifest bytes with OpenSSL RSA-PSS
SHA-256 (32-byte salt), validates the signed schema, then verifies the selected
archive's byte count and SHA-256 before safe extraction. Archive members must
be normalized regular files or directories; links, device files, FIFOs,
traversal, absolute paths, duplicate members, and oversized archives are
rejected. Client archives contain `bin/Skillhold.Agent`. Server archives
contain `bin/Skillhold.Server` and `wwwroot` (the packaging layout may place
the latter at `bin/wwwroot`).

The default catalog is `ORIGIN/release.json`. With
`--release-version 0.6.0`, the installer selects
`ORIGIN/0.6.0/release.json`, its signature, and its artifacts; the signed
manifest version must equal the requested version.

The companion normally uses a per-user `skillhold-agent.service`. When root
is the account running the coding agents, explicitly pass `--allow-root` to
install the companion for root's personal home. It uses system units under
`/etc/systemd/system`, with `User=root`, the recorded `HOME` and discovery
environment, and `multi-user.target` startup. This opt-in is independent of
development trust and HTTP flags. It does not permit root server installation.

Both scopes invoke the portable agent with explicit config/data roots, restart
after failures and send SIGTERM for graceful shutdown. The server mode keeps
its separate user `skillhold-server.service` and private environment file.
A missing systemd manager fails automatic registration with an actionable
error. `--enable-linger` applies only to user scope and never invokes sudo.

Without `--allow-root`, UID 0 is refused except for the existing disposable
`--development --no-systemd` fixture path. `--no-systemd` records foreground
operation and registers no automatic startup.

Lifecycle commands are implemented in the hosted entry point:

```text
install.sh install       download, verify, install and register
install.sh pair          invoke the agent's HTTPS pairing flow
install.sh status        report unit, paths and non-secret agent state
install.sh diagnostics   check the unit and run agent diagnostics
install.sh repair        recreate locally owned lifecycle units
install.sh start|stop|restart
install.sh uninstall     stop/remove owned app files and preserve data
```

`uninstall` removes a link only when the deployment registry still proves its
exact target. A copied deployment is removed only when its marker and file
fingerprint still match the registry; modified, missing, or ambiguous entries
are retained and reported. Config, the SQLite state database, durable
outbox, shared skills, local-only data, and server storage remain in place.
Release directories and the active link are removed only when their private
marker, manifest hash, and release-tree fingerprint still verify; tampered or
unknown application entries remain with a diagnostic.

When invoked from a saved installer file, the script retains itself as
`app/bin/skillhold-install` for later lifecycle commands. A piped `curl | sh`
process cannot read its source bytes back, so it reports that the operator
should save the hosted script for later local lifecycle use.

For local development, download `install.sh` and `release-public-key.pem`
from the Devices page, then use the host's LAN address:

```sh
sh ./install.sh --origin http://<LAN-host>:5173/api/development/downloads \
  --development --public-key ./release-public-key.pem --allow-http \
  --pair --server http://<LAN-host>:5173
```

Approve the code in the dashboard. An external key requires `--development`;
HTTP additionally requires `--allow-http`. The companion checks the public
bootstrap reports Development before sending any device or pending-pairing
credential over HTTP, including on later runs. Production retains HTTPS and
its embedded key. Signatures and hashes are checked for development downloads.
Download URLs never contain enrollment credentials.

For headless SSH pairing, keep the SSH session open while approving the code.
A missing user systemd manager makes automatic startup fail with the unit path
and next action. The install preserves verified files so it can be repaired
when the manager is available. `--no-systemd` explicitly selects foreground
operation; run the installed agent with the same `--config-root` and
`--data-root` values. Foreground operation ends when its session/process ends.
For user scope after logout, obtain administrator authorization for lingering,
then use `--enable-linger` or have the administrator enable it with `loginctl`.
Root system scope uses boot startup instead of lingering. The installer never
invokes sudo or changes firewall rules. Verify real login, logout and reboot
behavior on the intended systemd host.

Use `install.sh stop` before troubleshooting, `install.sh repair` to recreate
an owned unit, and `install.sh uninstall` to remove the application. Repeat
installs, repair and uninstall retain enrollment, settings, skills, unmanaged
files and pending edits; dashboard device revocation is a separate operation.
The retained `app/bin/skillhold-install` reads its installation context, including
account, home, roots, scope and discovery environment. A separately downloaded
script needs `--install-root` to locate a relocated installation. Conflicting
root or scope overrides are refused. Existing installations without a context
keep their previous explicit-root behavior until reinstalled.
