# Skillhold

Skillhold is a single-user, self-hosted service for keeping personal coding-agent skills consistent across Windows and Linux devices. This repository is in staged development. The portable background service can pair with the server and synchronize shared skill folders. Per-coding-agent deployment and OS installation arrive in later stages.

## Prerequisites

- Node 24.18.0
- pnpm 11.9.0 through Corepack
- .NET SDK 10.0.112 or a later patch in the same feature band selected by `global.json`

## Start here

```sh
pnpm restore
pnpm build
pnpm test
pnpm dev
```

Before the first start, set `Authority__BootstrapSecret` to a high-entropy value. The web app then guides the operator through creating the single owner account. The ASP.NET process exposes `GET /api/bootstrap`, which reports its build version and supported protocol range. See [server configuration](docs/server-configuration.md) for SQLite storage, HTTPS, trusted proxy and credential lifetime settings.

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

The background service synchronizes the managed shared cache only. It does not deploy skills into Codex, Claude Code, Cursor or OpenCode yet, and it does not scan local-only personal skill folders.

See [AGENTS.md](AGENTS.md) for commands and dependency boundaries. Architecture decisions and stage handoffs live in `docs/implementation/`.
