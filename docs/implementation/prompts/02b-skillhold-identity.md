# Stage 02B: Skillhold identity migration

Read ../SHARED-BRIEF.md, ../PROGRESS.md and ../handoffs/02.md. Verify the Stage 02 base and review the current code, migrations, stored file format and generated contracts before editing. This stage sits between the completed canonical library and the first durable device clients.

## Outcome

The product, code and runtime identify as Skillhold. Existing Stage 02 installations retain their accounts, device credentials, skill IDs, immutable revisions and recoverable library data. Stage 03 can establish persistent client paths and protocol names under one settled identity.

## Required identity

- Product and display name: `Skillhold`. Filesystem/package slug: `skillhold`.
- .NET solution, projects, assemblies and root namespaces: `Skillhold.sln` and `Skillhold.*`.
- pnpm workspace scope: `@skillhold/*`.
- Public protocol headers: `X-Skillhold-Protocol` and `X-Skillhold-Bootstrap`. Keep protocol version 1 unless a behavior change independently requires a version change.
- Browser cookies: `__Host-skillhold_session` in production and `skillhold_session` for the allowed development case. Authentication schemes, claims and request-item keys use the `Skillhold` or `skillhold` identity consistently.
- Generated OpenAPI filename: `skillhold-v1.json`. Reserved event schema identifiers use `https://skillhold.invalid/schemas/...`; do not depend on an unregistered public domain.
- New revision-store metadata and temporary files: `.skillhold-manifest.json` and `.skillhold-tmp-`. Compatibility readers retain the old names only where Stage 02 data requires them.
- Reserved later-stage executable and service identifiers: `skillhold-agent`, `skillhold-server`, `skillhold-tray` and `skillhold-updater`.
- Reserved Stage 03 roots: `$XDG_CONFIG_HOME/skillhold`, `$XDG_DATA_HOME/skillhold` and `$XDG_STATE_HOME/skillhold` on Linux, with their documented home-directory fallbacks; `%LOCALAPPDATA%\Skillhold` on Windows.
- Keep semantic API routes, database table names, migration numbers, `Authority` and `Library` configuration sections and stable domain identifiers unchanged when they do not expose the old product identity.

## Work

- Rename the .NET solution, project files, package identities, root namespaces, assembly names, references, build scripts and CI paths. Rename pnpm workspace package scopes and imports. Update lockfiles through the package tools rather than editing generated metadata by hand.
- Change public and internal identity strings, including browser title and copy, CLI help and output, server and agent display names, configuration examples, log labels, authentication schemes, cookie names, claims, HTTP headers and runtime diagnostics. Preserve authentication across the transition or document and test an explicit reauthentication step. Never print credentials.
- Update the C# transport and event contracts, OpenAPI source/title, event schema identifiers and references. Regenerate the TypeScript client and check contract drift. Keep protocol version behavior deliberate; a name change alone must not imply a new wire version.
- Migrate existing Stage 02 SQLite databases in place. Preserve account sessions or define a safe reauthentication path, paired device credentials, operation replay records, durable cursors, stable skill and revision IDs, tombstones, conflict records and immutable revision bytes. Keep old migration history valid. Test against a database and file store created by the Stage 02 build, including restart and recovery paths.
- Handle the existing `.skillsync-manifest.json`, `.skillsync-tmp-` and other reserved `.skillsync-` file markers. Define how old stored revisions and interrupted staging or quarantine content are read or recovered, then write new Skillhold markers for new data. Avoid permanent dual-brand aliases in commands, package names, public protocol or normal storage output. A narrow legacy reader or one-time migration may remain only where existing data requires it, with tests and a removal condition.
- Add a small restrained Skillhold visual mark to the current shell and update its accessible label. Keep the existing layout and visual contract. Full dashboard and brand polish belong to Stage 05.
- Audit documentation and fixtures for current identity. Keep historical handoffs, old commit references and old PR URLs as historical records; add a new handoff instead of rewriting them. Do not claim a domain, trademark, repository or remote rename unless separately completed.
- Carry the required identity into later work: Stage 03 client configuration/data roots, local SQLite and outbox paths use Skillhold names; Stage 06 installer, executable, service, scheduled-task and notification identifiers do likewise; Stage 07 release artifacts, manifest URLs/fields, signing metadata and updater identifiers use Skillhold. Record the identifiers in this stage's handoff so later stages do not improvise alternatives.

## Delegation

Use `gpt-6.1-sol-low` for substantive disjoint work. Use `gpt-6-luna-xhigh` only for simple, bounded tasks. Suitable ownership splits are .NET project and runtime identity, web and pnpm identity, and migration compatibility tests. The coordinator owns shared contracts and migrations unless explicitly assigned, integrates the changes, reviews the whole diff and runs acceptance checks. Workers must not edit generated output by hand or migrate the same database concurrently.

## Acceptance

Build, test, lint, format and contract checks pass with the pinned toolchains on available platforms. A fresh Skillhold installation starts, authenticates, pairs a device and publishes a complete skill revision. An existing Stage 02 database and file store open under Skillhold without changed IDs, lost credentials or modified immutable bytes. Retry an old operation ID and verify exact replay. Exercise old manifest and temporary-marker recovery, interrupted publication and canonical projection restart. Verify cookies, headers, claims, CLI output, browser labels and generated API/event schemas use the chosen identity. Search active source, build, runtime and current docs for legacy names; every remaining match must have a documented historical or migration reason. Record unavailable Windows or browser checks honestly.

## Finish

Create the stage PR and handoffs/02b.md. Record the base commit and PR relationship, naming contract, migration and rollback limits, remaining legacy readers, checks and platform coverage. Update PROGRESS.md. Do not implement Stage 03 synchronization, rename the remote repository, register a domain or claim trademark clearance.
