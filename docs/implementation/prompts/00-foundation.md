# Stage 00: repository and architecture foundation

## Read and establish context

Read ../SHARED-BRIEF.md and ../README.md. This is the first stage. Inspect the chosen repository, existing files and AGENTS.md. If this is an existing app, identify conflicts before restructuring it; do not overwrite unrelated content.

Copy the supplied implementation pack into docs/implementation, excluding archives and the generated ALL-PROMPTS.md duplicate. Create PROGRESS.md and handoffs/00.md. Preserve the canonical individual prompts so future agents can run independently. Product name remains a working name; no branding exercise is needed.

## Outcome

A buildable mixed TypeScript/C# monorepo with CI, explicit sync contracts, a restrained dark UI shell and a documented architecture that subsequent stages can extend.

## Work

- Pin supported .NET 10 SDK and frontend toolchain versions. Establish pnpm workspace, .NET solution, deterministic root build/test/dev commands, formatting, lint, generated-code conventions and lockfiles.
- Scaffold real minimal server and console agent entry points that start and report their version. Do not fake pairing or sync. Windows-only projects must not prevent Linux builds of portable projects.
- Add contracts for stable skill/device/target IDs, revisions, operation IDs, scope, manifests, capabilities and desired/observed states. Keep transport and persistence models distinct where necessary.
- Write ADRs for single server authority, immutable revision model, whole-skill conflicts, durable outbox, SQLite/filesystem journaling, per-user process privilege, local-only isolation and client update rollback.
- Define protocol version negotiation and bootstrap API shape. Propose OpenAPI generation and event-schema validation; demonstrate generated TypeScript types with a small real endpoint.
- Create the web shell with React Router, TanStack Query and custom CSS. Establish tokens, typography, focus states, spacing, buttons, fields, navigation and list styling. Use accessible primitives if useful. No title eyebrows, hero copy or ornamental metric cards.
- Navigation can reserve Library, Devices, Activity and Settings. Unimplemented pages must clearly be unavailable, never look like successful mock integrations.
- Add CI jobs for frontend and cross-platform .NET builds/tests. Include Windows and Linux runners; isolate Windows tray build. Add secret-free fixture conventions.
- Document repository commands and boundaries in AGENTS.md, including mandatory `gpt-6.1-sol-low` delegation for substantive implementation tasks, `gpt-6-luna-xhigh` for simple, bounded tasks, and main-agent review.
- Specify how workers handle migrations/contracts/worktrees and how stage handoffs are recorded.

## Delegation

Parallel `gpt-6.1-sol-low` workers may own .NET scaffolding, frontend shell and CI/docs. The coordinator first fixes contracts and ownership, then integrates. A separate `gpt-6.1-sol-low` worker reviews dependency boundaries and brief coverage.

## Acceptance

- Clean checkout restores and builds with documented commands.
- API-client generation is reproducible and a drift check exists.
- Web shell loads, routes and works at desktop/narrow widths with keyboard focus visible.
- Portable projects build on Linux; Windows-specific project builds on Windows or is explicitly reported as not yet run.
- No credentials, fake production URLs or artificial working sync UI.
- ADRs define unresolved platform checks without quietly dropping requirements.

## Finish

Apply the shared PR/worktree process. Include browser evidence for the visual foundation, CI results, contract decisions and next-stage instructions in handoffs/00.md. Do not proceed to stage 01 automatically.
