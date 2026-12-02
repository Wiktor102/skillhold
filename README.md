# Skillhold

Skillhold is a single-user, self-hosted service for keeping personal coding-agent skills consistent across Windows and Linux devices. The dashboard manages shared skills, machine-local skills, complete-folder editing, conflicts, device selections and signed client updates. Background clients synchronize and deploy personal skills to Codex, Claude Code, Cursor and OpenCode.

Stage 10 adds native Windows MSIX packaging, graphical pairing and user-controlled startup. Development onboarding includes local signed companion downloads and LAN access. Production signing, HTTPS hosting and native lifecycle acceptance remain rollout gates. See the [operations runbook](operations/runbook.md), [release checklist](operations/release-checklist.md) and [implementation progress](docs/implementation/PROGRESS.md) for current evidence and limits.

Planned [Stage 10A](docs/implementation/prompts/10a-windows-ui.md) modernizes the
small Windows pairing and status/preferences UI after native installation and
before Stage 11 Docker hosting. It preserves the separate background agent;
skill management remains in the web dashboard. This UI migration is not implemented.

## Prerequisites

- Node 26.12.1
- pnpm 11.9.0
- .NET SDK 10.0.112 or a later patch in the same feature band selected by `global.json`

## Start here

```sh
npm install --global pnpm@11.9.0
pnpm restore
pnpm dev
```

Run `pnpm restore` once after checkout. Then `pnpm dev` starts the dashboard at `http://127.0.0.1:5173` in Development mode and makes it accessible on the network at `http://<server-ip>:5173`. Explore the [Skillhold landing page](http://127.0.0.1:5173/about/) for an overview of skill sharing and setup instructions. Vite forwards API and hub requests to the server at `http://127.0.0.1:5050`. The first startup prepares missing self-contained companion packages automatically. Devices provides installer downloads and explicit development-trust pairing instructions for that network address. Ctrl+C stops both services.

Use `pnpm dev:packages` to refresh downloads after package-input changes. The dashboard marks stale downloads and shows a server-driven DEV indicator. See [local development](docs/development.md) for platform availability, Windows package import, HTTP trust, headless SSH, repair and uninstall.

The launcher waits for the backend to respond before starting Vite. The first .NET build can take longer than later starts; a backend startup failure stops the launcher.

Development data and private bootstrap/signing material persist across linked worktrees in `skillhold-dev/` under Git's common directory, reported by `git rev-parse --path-format=absolute --git-common-dir`. Within that directory, `data/` holds the database and library, and `bootstrap-secret` holds the initial setup secret. The launcher prints the shared state and secret file paths, never the secret's contents. Open the printed secret file locally and enter its value in the dashboard to create the owner account. Subsequent starts, including from another linked worktree, retain the account, library and device pairing. Build outputs remain checkout-local in ignored `.dev/`. Explicit `Authority__BootstrapSecret`, `Authority__DatabasePath`, `Library__StoreRoot` and `Library__CanonicalRoot` environment settings override these defaults.

Use `pnpm build` for a release build and `pnpm test` for the test suites. The ASP.NET process exposes `GET /api/bootstrap`, which reports its build version and supported protocol range. See [server configuration](docs/server-configuration.md) for SQLite storage, HTTPS, trusted proxy and credential lifetime settings.

## Run the background service

Build the repository, then enroll a computer from a trusted terminal:

```sh
dotnet run --project apps/agent/Skillhold.Agent.csproj -- pair --server https://skillhold.example --name "Workstation"
```

Approve the displayed code in the dashboard. The pairing secret and device credential are never printed. Run synchronization in the foreground with:

```sh
dotnet run --project apps/agent/Skillhold.Agent.csproj -- run
```

`status` reports connectivity, queued work and conflicts. `diagnostics` checks configuration, authorization and protocol compatibility. All commands accept `--config-root` and `--data-root` for isolated testing. `run --once` performs one startup reconciliation and exits.

Linux defaults follow `$XDG_CONFIG_HOME/skillhold`, `$XDG_DATA_HOME/skillhold` and `$XDG_STATE_HOME/skillhold`, with `~/.config`, `~/.local/share` and `~/.local/state` fallbacks. Windows uses `%LOCALAPPDATA%\Skillhold`. Credential files use owner-only Unix permissions. Windows encrypts the credential for the enrolled user with DPAPI.

Target selection uses the Devices page. The service inventories personal roots and changes only explicitly owned deployments. Machine-local contents stay on their owning computer until explicit promotion. Project skills are excluded. See [deployment configuration](docs/agent-deployment.md) for path overrides, shared discovery paths and copied-edit recovery.

Signed installers provide Linux user systemd and Windows Task Scheduler registration. A Linux companion can use root-owned system services through explicit `--allow-root` when root owns the coding-agent home. Windows notifications use a separate tray process. Start with the [first rollout procedure](operations/runbook.md#first-rollout); source installers deliberately fail until a verification key is supplied or embedded in prepared packages.

See [AGENTS.md](AGENTS.md) for commands and dependency boundaries. Architecture decisions and stage handoffs live in `docs/implementation/`.
