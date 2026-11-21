# Repository guide

Read `docs/implementation/SHARED-BRIEF.md`, the active stage prompt and the previous handoff before changing product behavior.

## Commands

- `pnpm restore` installs the pinned Node workspace and restores the .NET solution.
- `pnpm build` regenerates the API client, then builds the web and portable .NET projects.
- `pnpm test` runs web and .NET tests.
- `pnpm lint` runs workspace linters.
- `pnpm format` applies the shared Prettier and C# EditorConfig rules throughout the repository.
- `pnpm format:check` checks TypeScript, CSS, JSON and C# formatting.
- `pnpm test:format-hook` verifies actual commits, staged formatting and preservation of unstaged edits in disposable Git repositories.
- `pnpm dev` runs the Vite web app on all interfaces and proxies API/hub requests to the loopback ASP.NET server in Development mode, with persistent data and private bootstrap/signing material shared across worktrees under the Git common directory's `skillhold-dev/`. Build outputs remain in ignored `.dev/`.
- `pnpm api:refresh` refreshes OpenAPI from the server and regenerates TypeScript.
- `pnpm api:check` checks the committed generated API types for drift.

Use Node 26.12.1 and pnpm 11.9.0 as pinned in `.node-version` and `package.json`,
and .NET SDK 10.0.112 as selected by `global.json`. `pnpm-workspace.yaml` enables
strict engine checks.

`pnpm install` and `pnpm restore` install the obligatory Husky pre-commit hook.
Every commit formats staged web/repository files with Prettier and staged C#
files with `dotnet format whitespace`. Keep the hook enabled. Formatting failures
block the commit, and lint-staged preserves unstaged edits. CI verifies the same
rules. See [formatting conventions](docs/formatting.md) for the source rules and
generated-file handling.

## Boundaries

- `apps/server` owns HTTP endpoints and server composition. It does not define shared domain contracts.
- `apps/agent` owns the portable background client entry point. OS lifecycle adapters stay outside it.
- `apps/web` consumes `packages/api-client`; it does not hand-copy HTTP response types.
- `packages/contracts` owns C# domain and transport contracts plus versioned OpenAPI and event schemas.
- `packages/api-client/src/schema.ts` is generated. Change the C# transport contract and OpenAPI source, then regenerate it.
- `packages/sync-core` contains portable synchronization logic. It must not depend on server, UI or OS lifecycle code.
- `packages/agent-adapters` contains target-agent adapters. It depends inward on contracts and sync core.
- Windows-only projects must stay out of portable Linux build jobs. Give them a separate Windows CI job.
- Persistence models belong to the persistence project. Map them explicitly to contracts instead of leaking database records across boundaries.

Do not log credentials, skill contents or local-only contents. Fixtures use synthetic IDs and content and must contain no secrets or real hostnames.

## Bug fixes

For bug fixes, trace the existing execution path and correct the behavior where it goes wrong. Reuse the code already responsible for that behavior. Add a helper, state, fallback, or second path only when the existing code cannot meet a concrete requirement. Before finishing, review the diff and remove anything the fix does not need.

## Agent execution

For the local Windows acceptance VM, use the project
[windows-acceptance skill](.agents/skills/windows-acceptance/SKILL.md) for launch,
smoke, resume, evidence and reset instructions. Its synthetic smoke does not
establish product acceptance or authorize a full suite.

Use `gpt-6.2-sol` with low reasoning effort for all subagents. Implementation stages require substantive delegation. Follow this model setting when an implementation prompt names a different model. Give workers disjoint ownership or separate worktrees. The coordinating agent owns migrations and shared contracts unless it explicitly assigns them, reviews the combined diff, and runs the acceptance checks itself.

Workers must not rewrite another worker's branch, edit generated output by hand or run migrations concurrently. Record decisions, checks, limits and the exact base relationship in `docs/implementation/handoffs/NN.md`. Update `docs/implementation/PROGRESS.md` when a stage changes state.
