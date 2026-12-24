# Repository guide

Start with the requested outcome. For ordinary maintenance, inspect the current code, the affected user flow, and the relevant PR.

When asked for an opinion, give one. Explain what happens from the user’s perspective, suggest the flow you would choose, and raise any decision that would change it. When asked for a preview, show it where requested and respect any approval point. When asked to update a PR, push the change, bring its description up to date, and resolve review threads whose findings you verified and fixed.

## Bug fixes

For bug fixes, trace the existing execution path and correct the behavior where it goes wrong. Reuse the code already responsible for that behavior. Add a helper, state, fallback, or second path only when the existing code cannot meet a concrete requirement. Before finishing, review the diff and remove anything the fix does not need.

## UI work

For UI work, follow Skillhold’s existing patterns. Make the primary action and current state clear through layout and wording. Check the affected flow in the browser and put requested screenshots inline in the conversation and PR where the decision is being made.

## PR workflow and docs

Put routine implementation notes in the PR (use relevant skill). Update user documentation when someone’s steps change.

Create a handoff only for a stage transition or when explicitly requested. Keep it to decisions, evidence, and remaining work that the next person would otherwise have to reconstruct. They should rather anwser why instead of how.

## CI limitations

Choose and run only those checks that exercise the change. GitHub Actions minutes matter here. Account for automatic runs on push and merge, and honor requests to skip, cancel, or rerun particular jobs. Say exactly what you verified and what remains uncertain.

## Working with stages

For a numbered implementation stage, read the shared brief, the stage prompt, and the previous handoff. Delegate a substantive part of the work (prefer gpt sol medium/low for more important changes and luna xhigh for tightly scoped work). Give each worker a distinct area of ownership or a separate worktree. Assign one owner to migrations and shared contracts, and run migrations sequentially. The coordinating agent reviews the combined diff and runs the stage acceptance checks.

When the stage changes state, update `docs/implementation/PROGRESS.md` and `docs/implementation/handoffs/NN.md`. Record the exact base, why consequential decisions were made, what the checks established, and what remains open.

## Development

Use the toolchain pinned in `.node-version`, `package.json`, and `global.json`. Run `pnpm restore` after checkout and `pnpm dev` to start the app. Choose the narrowest relevant check from the root `package.json`. Keep the staged-formatting hook enabled.

## Boundaries

- `packages/contracts` owns shared contracts and OpenAPI. After a transport change, run `pnpm api:refresh`. The web app consumes `packages/api-client`.
- Keep sync logic portable in `packages/sync-core`. Target-agent adapters depend inward on it. Keep OS lifecycle code outside `apps/agent` and Windows-only projects in Windows CI.
- Keep HTTP endpoints and composition in `apps/server`. Map persistence records to contracts at the persistence boundary.
- Keep credentials, skill contents, and local-only contents out of logs. Use synthetic IDs, content, and hostnames in fixtures.
