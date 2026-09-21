# SkillSync

SkillSync is a single-user, self-hosted service for keeping personal coding-agent skills consistent across Windows and Linux devices. This repository is in staged development. Phase 00 provides the build, contracts, portable processes and web shell. Pairing and synchronization are intentionally not implemented yet.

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

The web app uses Vite's development server. The ASP.NET process exposes `GET /api/bootstrap`, which reports its build version and supported protocol range. No endpoint should imply that pairing, persistence or synchronization works during phase 00.

See [AGENTS.md](AGENTS.md) for commands and dependency boundaries. Architecture decisions and stage handoffs live in `docs/implementation/`.
