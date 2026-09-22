# SkillSync

SkillSync is a single-user, self-hosted service for keeping personal coding-agent skills consistent across Windows and Linux devices. This repository is in staged development. Phase 01 adds persistent owner authentication, device pairing, scoped device credentials, revocation and device authority events. Skill library synchronization is intentionally not implemented yet.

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

The server can enroll and revoke devices, but it does not transfer or deploy skills yet.

See [AGENTS.md](AGENTS.md) for commands and dependency boundaries. Architecture decisions and stage handoffs live in `docs/implementation/`.
