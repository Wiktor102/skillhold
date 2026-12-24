# Local development and companion downloads

The server refuses development data from versions with editable library folders. Move the shared `data/` directory described below aside to start fresh.

Install Node 26.12.1, pnpm 11.9.0, .NET SDK 10.0.404 and Python 3. Linux
installation also uses curl, OpenSSL and Python 3. Restore once, then start:

```sh
npm install --global pnpm@11.9.0
pnpm restore
pnpm dev
```

The first startup builds a self-contained companion for the host's supported
platform. A Linux x64 host builds the Linux companion; a Windows x64 host builds
the Windows companion and native tray. Other hosts fail with an explicit
unsupported-platform message. No public release host or signing-key arguments
are needed. Packages are built locally and never published.

Open `http://localhost:5173`. The launcher prints the shared development state
path and the private bootstrap-secret file path. Read that file for initial
owner setup. The account, paired devices, library and signing keys persist across
worktrees in `skillhold-dev/` under `git rev-parse --path-format=absolute
--git-common-dir`. The main checkout and its linked worktrees use the same state;
independent clones remain separate. Stop one dev server before starting another
worktree, keeping the same dashboard address and ports. No re-pairing is needed.

Within that shared directory, `data/` holds the database and private revision store,
`bootstrap-secret` holds the setup secret, and `trust/` holds the RSA-3072 signing
material. Never share the private key, bootstrap secret or server data. Protect
the directory with the current user's ACL on Windows. Unix state directories
and private-key files have owner-only permissions. Packages and source identity
remain in each checkout's ignored `.dev/`, so downloads follow that checkout.

Branches that migrate the shared database may prevent an older branch from
running. Back up the complete shared state before testing such branches.

Vite listens on all host interfaces at port 5173 and proxies `/api` and `/hubs`
to the API on loopback port 5050. Allow inbound TCP 5173 only from your trusted
network using your host's firewall controls. The launcher does not change
firewall rules, and API port 5050 does not need LAN exposure. A VPN or routed
network must permit the same connection. Optional `SKILLHOLD_DEV_API_PORT` and
`SKILLHOLD_DEV_WEB_PORT` variables select different ports. Ctrl+C stops both
server and dashboard.

## Preview and publish the landing page

The public landing page is a separate static site in `apps/landing`. The Skillhold server
does not include it. The files run in the browser as they are, so there is no build step.
Preview them at `http://localhost:5180` with:

```sh
pnpm dev:landing
```

To publish the page, upload that folder to any static host. It works at the root of a
domain or in a subfolder.

## Build, test and run the companion from source

Use `pnpm build` for a release build and `pnpm test` to run the test suites.
To pair and run the companion from a checkout, use your server URL in the
first command and approve the displayed code in the dashboard before running
the second command.

```sh
dotnet run --project apps/agent/Skillhold.Agent.csproj -- pair --server https://skillhold.example --name "Workstation"
dotnet run --project apps/agent/Skillhold.Agent.csproj -- run
```

Use `status` for connectivity, queued work and conflicts, or `diagnostics` for
configuration, authorization and protocol compatibility. For isolated tests,
set `--config-root` and `--data-root`. Use `run --once` for one reconciliation.

## Install the companion

You can manage shared skills in the dashboard without pairing. To edit installed files or use skills with coding agents, pair the companion on each computer, including the server host.

Open **Devices > Add device** and choose Windows or Linux. If you opened the dashboard on `localhost`, use the development server address field to enter the host's LAN address when installing on another device. Download the Windows package or run the Linux command as the enrolled user. Compare the code on the new device with the one in the dialog before selecting **Codes match**. If the dialog is closed, you can also confirm the request in the Devices banner. Downloads and URLs contain no device credentials.

The downloaded Linux installer stays POSIX shell. Windows uses a signed native
MSIX and graphical first-run setup, with no PowerShell 7 prerequisite. Configure
the external development certificate and increasing build sequence as described
in [Windows installation](../install/windows/README.md). Download buttons appear
only for built and verified platforms; Linux does not build Windows packages.

Development HTTP requires both development trust and an explicit transport
choice. Linux uses `--development --public-key ./release-public-key.pem
--allow-http`; Windows uses the explicit Development HTTP checkbox in graphical setup. Pairing still needs owner approval. Before
sending enrollment or device credentials over HTTP, the companion checks that
the unauthenticated bootstrap identifies a Development server. It refuses HTTP
without that choice or against a production bootstrap. Redirects are rejected.

Pin the development public key through a trusted channel and compare it with
`trust/release-public-key.pem` in the printed shared state directory on the host. Downloading a new public key over
HTTP does not authenticate the network by itself. This flow is for a trusted
local development network. Production retains HTTPS, embedded production trust
and rejection of development manifests and versions. Development routes are
unavailable outside the server's Development environment. The DEV indicator
comes from that environment, independently of the frontend build mode.

Use an isolated temporary home when testing skill discovery or sync.

## Rebuild and identify downloads

```sh
pnpm dev:packages
```

Startup reuses a complete cached package only after signature and hash
validation. It rebuilds missing or invalid packages automatically. Source edits
keep existing downloads available but mark them stale. The running launcher
refreshes the source fingerprint every three seconds; the dashboard refreshes
status every ten seconds. An explicit package rebuild stages and validates all
assets before publication. Do not treat an older download as the edited source.

`VERSION` is the authoritative SemVer product source, currently retaining the
candidate's 0.7.0 baseline. .NET project versions and packaging defaults read it.
The root pnpm package's 0.0.0 is private workspace tooling metadata, not a product
release. Local builds identify themselves as `0.7.0-dev.<short-sha>[.dirty]` and
record the full commit and package-input SHA-256 fingerprint. The fingerprint
changes across successive dirty edits, unlike the display version. Protocol 1
and client state schema 1 remain separate. Historical fixtures keep their
original versions. This stage assigns no public release or update channel.

## Supply Windows-built packages to a Linux host

Use the same committed checkout and matching package inputs on a Windows x64
build host with the pinned SDK, Windows SDK and the external certificate/build
parameters from [Windows installation](../install/windows/README.md):

```sh
pnpm restore
pnpm dev:packages
```

Copy only that host's `.dev/packages` directory to a private transfer directory
on the Linux host. Do not copy its private signing key, bootstrap secret or
server data. Then explicitly import it:

```sh
pnpm dev:packages --import-windows /absolute/transfer/packages
```

The explicit import trusts the supplied directory's development public key,
verifies its signature and hashes, requires matching version, full source commit
and input fingerprint, and checks the complete native payload. Signed MSIX bytes cannot be repinned.
Provision the same RSA development release key securely on both build hosts
before building their packages, separately from the Windows signing certificate.
Keep its private key outside transferred packages and source control. A mismatched
embedded release key causes import to fail. Import preserves the MSIX signature
and signs the combined manifest locally. It does not build Windows binaries on Linux
or prove native behavior; Windows CI and interactive desktop acceptance still
matter. Differences in checkout bytes or dirty edits must be reconciled first.
An ordinary refresh returns to the host's local platform; repeat the import when
refreshing combined downloads.

## Stop, repair and remove a trial installation

Keep the downloaded installer to run lifecycle commands. Linux examples:

```sh
sh install.sh stop
sh install.sh repair
sh install.sh uninstall
```

For native Windows, use Windows Settings to uninstall or reinstall the signed
MSIX to repair binaries. State and skill folders are retained; revoke enrollment
separately. The following commands apply only to an existing legacy script
installation using PowerShell 7.4+:

```powershell
pwsh -File ./install.ps1 -Operation Stop
pwsh -File ./install.ps1 -Operation Repair
pwsh -File ./install.ps1 -Operation Uninstall
```

Repeat installs preserve enrollment, settings, private data and pending edits.
Explicit development installs can refresh verified development releases after a
rebuild, including changed package bytes with the same display version or a new
source commit. The installer stops owned background tasks and refuses an active
foreground companion or pending update. Stop foreground clients first. Failed
replacement restores the previous release selection; check status and restart
it after correcting the failure. Production release directories remain immutable.
Stop before repair. Use the retained `app/bin/skillhold-install` for Linux
operations; it reads recorded roots and service scope. A separately saved script
needs `--install-root` for a relocated installation. Windows keeps its custom
root options. Uninstall
preserves configuration, state, skills and unmanaged files by default. Review
retained data before removing it separately. Revoking a device in Devices is a
separate action that invalidates its credentials. See
[Linux lifecycle](../install/linux/README.md) and the
[operations runbook](../operations/runbook.md) for ownership and recovery details.

## Headless Linux and disposable tests

Over SSH, run the installer as the account running the coding agents and approve
the displayed code in a separate dashboard session. If that account is root,
add `--allow-root` to the Linux companion command. It records root's home and
discovery overrides and installs root-owned system services under
`/etc/systemd/system` with boot startup. This flag does not change development
signing, HTTP or pairing requirements, and does not apply to server installation.
Ordinary user background operation requires a working `systemctl --user` manager. The installer reports missing managers and
failed registration as failures instead of promising background sync. Logout
survival needs authorized lingering. `--enable-linger` requests it explicitly
and never invokes sudo; an administrator may need to authorize `loginctl
enable-linger <user>` on the real host. A foreground process does not demonstrate
logout survival.

For disposable container tests without a user manager, explicitly use
`--no-systemd --no-start` and separate `--install-root`, `--config-root`,
`--data-root` and `--systemd-user-dir` paths. Pair/run the installed binary with
the same config/data roots and isolate every coding-agent home using the
[deployment settings](agent-deployment.md). Never point acceptance fixtures at
personal skill directories. Uninstall with those same overrides afterward.
Stop an explicitly launched foreground client with Ctrl+C or SIGTERM; the
installer's service stop command reports foreground scope rather than managing
that process. Disposable root system-scope tests must redirect units with
`--systemd-system-dir` and mock the lifecycle controller; they must never target
this host's system units. Real systemd boot/logout/recovery, authorized user
lingering and Windows interactive lifecycle remain
unverified unless tested on those platforms.
