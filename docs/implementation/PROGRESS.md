# Implementation progress

Updated 2026-09-21.

| Stage | Status | Branch or PR | Evidence |
| --- | --- | --- | --- |
| 00 | Complete locally | Foundation commit `91c49a3` on `stage/00-foundation`; no remote is configured | Linux restore, format, lint, build, tests, contract drift checks, and browser verification passed |
| 01 | Not started | None | Must begin only after stage 00 review |
| 02-08 | Not started | None | See the individual prompts |

## Stage 00 result

The repository now has a pinned pnpm and .NET 10 workspace, portable server and agent processes, shared sync contracts, reproducible OpenAPI-to-TypeScript generation, event-schema validation, a restrained React shell, architecture records, and Linux/Windows CI definitions.

The original supplied pack remains at `docs/skills-sync-implementation/` and is ignored by Git. Its canonical files were copied into `docs/implementation/`; the generated `ALL-PROMPTS.md` duplicate and archives were excluded.

Linux validation passed with Node 24.18.0, pnpm 11.9.0, and .NET SDK 10.0.112. The Windows portable workflow is defined but has not run because this repository has no remote. The Windows tray project is intentionally absent and stays isolated from portable builds.

Stage 01 prerequisites are the contracts in `packages/contracts`, the API client in `packages/api-client`, and the ADRs in `docs/implementation/adr`. Branch from the current `stage/00-foundation` head, which contains foundation commit `91c49a3` plus its handoff metadata update.
