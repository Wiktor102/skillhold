# Implementation progress

Updated 2026-09-22.

| Stage | Status | Branch or PR | Evidence |
| --- | --- | --- | --- |
| 00 | Complete locally | Foundation commit `91c49a3` on `stage/00-foundation`; no remote is configured | Linux restore, format, lint, build, tests, contract drift checks, and browser verification passed |
| 01 | Complete locally | Implementation commit `c5552f9` on `stage/01-server-auth`; no remote is configured | Linux restore, format, lint, build, 7 web tests, 13 .NET tests, contract checks and API drift checks passed |
| 02-08 | Not started | None | See the individual prompts |

## Stage 00 result

The repository now has a pinned pnpm and .NET 10 workspace, portable server and agent processes, shared sync contracts, reproducible OpenAPI-to-TypeScript generation, event-schema validation, a restrained React shell, architecture records, and Linux/Windows CI definitions.

The original supplied pack remains at `docs/skills-sync-implementation/` and is ignored by Git. Its canonical files were copied into `docs/implementation/`; the generated `ALL-PROMPTS.md` duplicate and archives were excluded.

Linux validation passed with Node 24.18.0, pnpm 11.9.0, and .NET SDK 10.0.112. The Windows portable workflow is defined but has not run because this repository has no remote. The Windows tray project is intentionally absent and stays isolated from portable builds.

Stage 01 prerequisites are the contracts in `packages/contracts`, the API client in `packages/api-client`, and the ADRs in `docs/implementation/adr`. Branch from the current `stage/00-foundation` head, which contains foundation commit `91c49a3` plus its handoff metadata update.

## Stage 01 result

The server now persists its owner account, browser sessions, throttles, pairings, device credentials and bounded audit history in a versioned SQLite schema. Initial setup requires a configured high-entropy bootstrap secret. Browser access uses PBKDF2 password hashing, expiring `HttpOnly` cookies and session-bound CSRF tokens. Production rejects direct HTTP after trusted proxy processing.

Device enrollment uses a short display code plus a separate one-use random secret. Approval, denial, claim, protocol negotiation, device-scoped heartbeat, credential rotation and revocation run against real SQLite state. Device bearer verifiers are hashed. Revocation invalidates active SignalR access, and SignalR messages remain reconciliation prompts rather than durable acknowledgements.

The web shell has real setup, login, logout and device approval screens. Generated OpenAPI types remain the web contract source. Skill synchronization is still absent by design.

Stage 01 was reviewed by a separate Luna-max worker after integration. The review found and drove fixes for blank bootstrap setup, production HTTP handling, oversized login inputs, terminal pairing retention, SignalR revoke races and migration file permissions. T3 browser automation was unavailable, so visual browser inspection remains unverified. No remote exists, so the required PR could not be opened.
