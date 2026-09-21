# Stage 04: coding-agent deployment and local-only skills

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/03.md. Verify dependency commits.

## Outcome

Shared and machine-local personal skills can be enabled independently where supported for Codex, Claude Code, Cursor and OpenCode, with safe ownership and real per-target acknowledgements.

## Work

- Verify current personal/global discovery directories and configuration overrides from authoritative docs or relevant local agent behavior. Record a dated adapter/path capability matrix with sources.
- Detect installed/configured targets without launching authenticated coding sessions. Allow explicit target-root overrides. Project discovery stays disabled.
- Implement per-device/per-target selection and desired-vs-observed deployment state. Detect shared discovery-path coupling and present an honest constraint rather than independent fake toggles.
- Own exact deployment paths through a registry. Preflight and refuse unrelated existing paths. Adoption/import must be explicit and preserve originals.
- Implement per-skill safe link deployment where supported; validate junction/symlink targets and contained roots. Support copy fallback, including environments without link privileges.
- Detect external edits through links and copies. Attribute them to skill/base revision; propagate shared edits through stage 03. Competing copies produce conflicts rather than arbitrary winners.
- Apply updates without overwriting dirty copies. Disable removes only owned deployment, preserving source and user edits. Partial failures preserve rollback/recovery information.
- Inventory machine-local personal skills. They remain local and outside shared backups. Support local enabling/disabling on that machine, explicit read/edit through an online owner device and explicit promotion to shared.
- Server-mediated local-only read/edit requests must be bounded, authorized, unavailable offline and not retained as shared content. External local edits update metadata/status.
- Mark built-in/plugin-managed and other unmanaged entries clearly. Do not mutate them automatically.
- Expose all required APIs/events and contract types for the dashboard.

## Delegation

Assign workers distinct adapters/platform checks, common deployment engine and local-only workflow/tests. Coordinator owns adapter interface, ownership invariants and any shared-path decisions. Independent review targets deletion/copy overwrite risks.

## Acceptance

Use temporary user homes and fixtures for all four targets. Test link and copy modes, custom homes, Unicode/case collision, dirty copy, missing target, shared discovery directory, failed deployment, disable/re-enable and restart recovery. Preserve every unmanaged fixture byte.

Local-only edits never appear in another device's cache or shared snapshots. Explicit promotion creates a managed shared identity. Agent file application and running-agent reload are distinguished.

Tests requiring actual installed providers must be marked separately from path-fixture tests.

## Finish

PR/handoffs/04.md include the verified adapter matrix and honest per-target limits. Never test by overwriting the user's real skill directories.
