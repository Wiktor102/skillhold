# Skillhold Linux bootstrap

`../install.sh` is the hosted Linux entry point.  Release packaging replaces
`__SKILLHOLD_RELEASE_PUBLIC_KEY_PEM__` with the pinned production RSA public
key and may replace `__SKILLHOLD_RELEASE_ORIGIN__` with the HTTPS release
origin.  A source checkout with neither value configured refuses to install.

The script supports Linux x64 only.  It downloads `release.json` and the
base64 `release.sig`, verifies the exact manifest bytes with OpenSSL RSA-PSS
SHA-256 (32-byte salt), validates the signed schema, then verifies the selected
archive's byte count and SHA-256 before safe extraction.  Archive members must
be normalized regular files or directories; links, device files, FIFOs,
traversal, absolute paths, duplicate members, and oversized archives are
rejected.  Client archives contain `bin/Skillhold.Agent`.  Server archives
contain `bin/Skillhold.Server` and `wwwroot` (the packaging layout may place
the latter at `bin/wwwroot`).

The default catalog is `ORIGIN/release.json`.  With
`--release-version 0.6.0`, the installer selects
`ORIGIN/0.6.0/release.json`, its signature, and its artifacts; the signed
manifest version must equal the requested version.

The client unit is a per-user `skillhold-agent.service`.  It invokes the
portable agent with explicit `--config-root` and `--data-root` values, restarts
after failures, sends SIGTERM for graceful shutdown, and never runs as root
through a system unit.  The server mode has a separate
`skillhold-server.service` and private environment file.  `systemctl --user`
is attempted after the unit is written; a missing user manager leaves the
unit on disk with an actionable warning.  `--enable-linger` is the only path
that calls `loginctl`, and it never invokes `sudo` implicitly.

UID 0 is refused for ordinary client and server installs.  Disposable
development fixtures can opt into `--development --no-systemd`; that exception
never registers a root service or configures lingering.

Lifecycle commands are implemented in the hosted entry point:

```text
install.sh install       download, verify, install and register
install.sh pair          invoke the agent's HTTPS pairing flow
install.sh status        report unit, paths and non-secret agent state
install.sh diagnostics   check the unit and run agent diagnostics
install.sh repair        recreate a locally owned user unit
install.sh start|stop|restart
install.sh uninstall     stop/remove owned app files and preserve data
```

`uninstall` removes a link only when the deployment registry still proves its
exact target.  A copied deployment is removed only when its marker and file
fingerprint still match the registry; modified, missing, or ambiguous entries
are retained and reported.  Config, the SQLite state database, durable
outbox, shared skills, local-only data, and server storage remain in place.
Release directories and the active link are removed only when their private
marker, manifest hash, and release-tree fingerprint still verify; tampered or
unknown application entries remain with a diagnostic.

When invoked from a saved installer file, the script retains itself as
`app/bin/skillhold-install` for later lifecycle commands.  A piped `curl | sh`
process cannot read its source bytes back, so it reports that the operator
should save the hosted script for later local lifecycle use.
