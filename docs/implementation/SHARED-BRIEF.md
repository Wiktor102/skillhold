# Shared implementation brief

Read this file, the stage prompt, repository AGENTS.md files and previous handoffs before coding. Implement working software for the current stage, not scaffolding presented as complete features. Do not implement the entire roadmap in one session.

## Product

A single-user self-hosted web app manages personal agent skills across Windows, Linux and headless Linux. An always-on Linux server holds the canonical shared library. Background clients detect external filesystem edits, synchronize shared skills automatically to `HOME/.agents/skills` on every paired computer. Other supported personal roots are discovery sources, not deployment destinations. Machine-specific personal skills remain separate. Project skills are out of scope.

Skillhold is the chosen product identity. Stage 02B migrates the earlier SkillSync working name and existing Stage 02 data before durable device clients are built. Historical handoffs and repository URLs record their original names; they do not establish a permanent alias or claim that the repository, domain or trademark has changed.

The experience: use the dashboard's platform-specific installation guidance, approve pairing, find personal skills automatically, explicitly share a skill across computers, edit anywhere, see delivery status, get native notifications on all Windows clients and update selected clients from the dashboard. Linux uses a shell command; Stage 10 introduces native Windows installation and graphical first-run pairing.

## Team execution

- Main agent coordinates, designs boundaries, assigns work, integrates commits, reviews code, validates and files the PR. It owns correctness.
- Delegate substantive coding to `gpt-6.1-sol-low`. Use `gpt-6-luna-xhigh` only for simple, bounded tasks. Set explicit model overrides and use `fork_turns` none with sufficient context, or another supported fork mode that permits model selection.
- Parallelize only independent tasks. Respect concurrency limits. Give workers separate worktrees or genuinely disjoint file ownership. The coordinator owns migrations and shared contracts unless explicitly delegated.
- Request a separate `gpt-6.1-sol-low` review when useful, but the main agent must inspect the final diff itself.
- If `gpt-6.1-sol-low` is unavailable for substantive work, state that and obtain direction. Do not silently substitute another model or have the coordinator do all the coding.
- Use applicable skills: greenfield frontend design for stage 00, React best practices for React code, file-pr for PR creation. Later stages preserve the established UI. User requirements override decorative design defaults.
- Ask only about real blockers. Choose routine details, record decisions and proceed. Do not re-ask settled product choices.

## Git and handoffs

1. Inspect working tree, remotes, default branch and existing PRs. Preserve unrelated work.
2. Read docs/implementation/PROGRESS.md and predecessor handoff; verify dependency commits.
3. Create an isolated stage worktree and branch. Stage 00 handles an empty repository safely.
4. Integrate delegated work and inspect the whole diff against the actual PR base.
5. Run behavior tests, relevant build/type/lint checks and browser verification for UI changes.
6. Update PROGRESS.md and handoffs/NN.md with decisions, commits, checks/results, platform coverage, limitations, next-stage prerequisites and PR/base relationship. No secrets.
7. Reuse an existing stage PR or open a concise new PR explaining the outcome and validation. Mark ready only when the stage is complete.
8. Do not merge, publish releases or install into real user skill folders without explicit authorization.

Default to merged sequential PRs. Short stacks are allowed from passing pending parents; at most three unmerged stages. Record exact parent heads, repair bases after merges and verify unique diffs. Never rewrite another worker's active branch. Use force-with-lease only when branch ownership and authorization are clear.

Without a remote, finish local work and report the missing setup. Do not invent repository ownership or create remote repositories without permission. Missing real hosts, signing secrets or GUI access are unverified prerequisites, not fake successes.

## Stack and layout

Web: TypeScript, React, Vite, React Router, TanStack Query, custom CSS/CSS Modules. No Tailwind or imposed visual theme; accessible headless primitives are acceptable.

Editor: CodeMirror 6. Preview: react-markdown, remark-gfm and lazy-loaded Shiki. Do not execute Markdown scripts, MDX or raw HTML by default.

Server: ASP.NET Core/.NET 10 LTS, SQLite migrations, ordinary canonical files and immutable revision snapshots. Choose a small consistent data-access approach and document it.

Clients: .NET Worker/console executable with shared C# sync logic and OS lifecycle adapters. Separate Windows tray/UI process with Windows App SDK local notifications. [Windows companion UI](stage10a-windows.md) uses WinUI 3 for pairing and status/preferences, with one dispatcher and a direct Win32 tray bridge as recorded in [ADR-0012](adr/0012-windows-ui-lifetime.md). Native acceptance remains a separate Windows gate. The tray does not own syncing. The web dashboard retains skill management.

Transport: versioned HTTP API for operations/transfers, SignalR for timely events. Durable correctness never relies on receipt of a SignalR message. C# contracts generate TypeScript HTTP client/types through OpenAPI. Define and validate event schemas too.

Build: pnpm workspace and .NET solution, root orchestration commands, pinned toolchains and lockfiles. Avoid a large monorepo framework without a demonstrated need.

Distribution: self-contained platform packages and signed release manifests. Linux keeps its POSIX-shell installer. Stage 09 provides a complete temporary Windows script flow; Stage 10 validates MSIX first and uses MSI if concrete limitations require it. The updater helper remains separate where appropriate; Stage 10 adapts Windows updates to the chosen package model. Stage 12 hosts production companion assets on GitHub Releases and the Stage 11 server image on GHCR. These services distribute software, not live skill state.

Hosting: the API and built dashboard can run together in the non-root Docker/Compose server deployment added by Stage 11, with persistent server storage and controlled account bootstrap. Native systemd server installation remains supported. Companions run on each computer's operating system, outside the server container, to access personal skill folders and OS lifecycle facilities.

Versioning: follow [versioning.md](versioning.md). Stage 09 establishes one authoritative SemVer product version and development build/source identification. Stage 10 defines the Windows numeric version mapping; Stage 12 enforces versions across release tags, artifacts and image tags. The sync protocol version remains independent.

Suggested folders:

- apps/web
- apps/server
- apps/agent
- apps/tray-windows
- apps/updater
- packages/contracts
- packages/sync-core
- packages/agent-adapters
- packages/api-client
- install, deploy, tests/integration, tests/end-to-end, docs/implementation

## Sync invariants

- Skill identity is stable across rename and scope changes. New personal identities are device-local and persisted outside skill files; independent skills on different computers must not receive the same ID merely because their paths match. Sync complete folders including scripts, references, templates and binary assets.
- Shared skills have canonical server revisions. Local-only skills belong to a device and never enter shared snapshots, backup or other devices automatically.
- Local inventory can report metadata/status. Reading/editing local-only contents is an explicit action against the owning online device. Do not retain that content in shared storage or routine logs. Sharing is explicit and preserves the personal skill identity. Discovery registers metadata without copying or modifying files.
- Shared membership delivers automatically to every paired computer, independent of installed coding-agent executables. There are no per-agent or per-computer enable checkboxes. Personal skills remain at their owning location until an explicit action changes their scope.
- Separate desired state from observed state: canonical revision, local stored revision, per-computer applied revision, acknowledgement and error. Server save is not deployment success.
- Each mutation carries operation ID and expected base revision. Transactional server acceptance and idempotent retry are mandatory. Stale concurrent edits preserve both versions as conflicts; no wall-clock last-writer-wins.
- Initial conflict handling may operate on whole skills: keep canonical, use incoming, or keep incoming as a new skill. Conflict resolution also checks its base revision.
- Rename preserves identity. Deletion uses revisioned tombstones. Offline devices cannot resurrect deletions. Do not garbage-collect needed tombstones before a documented device-expiry/full-resync policy exists.
- Watcher events are hints. Debounce stable writes, rescan/hash and reconcile at startup, reconnect, periodically and after overflow.
- Suppress own changes by expected hashes and operation bookkeeping, not blanket ignored time windows. External edits during deployment must survive or become conflicts.
- Offline outbox is durable and retains the base revision plus content snapshot. Reconnect does not overwrite unsubmitted edits with fresh downloads.
- SignalR reconnect triggers cursor/revision reconciliation. Event IDs deduplicate activity/notifications. Clock accuracy is not required for correctness.
- Publish complete validated revisions. SQLite and filesystem changes require a recoverable journal; they are not one atomic transaction. Stage writes, verify content and recover after each interruption point. Do not claim cross-platform atomic directory swaps without verification.
- Distinguish editor rename/write cycles from actual deletion by stable rescans before proposing tombstones.
- Use portable relative paths. Reject traversal, absolute/UNC/device paths, ADS syntax, Windows reserved names, trailing dots/spaces, unsafe controls, excessive lengths, case/Unicode collisions and escaping symlinks/reparse points.
- Preserve raw bytes and line endings. Define Unicode collision policy and executable-bit behavior across Linux/Windows. Validate complete manifests before materialization.
- Bound total size, file count and transfers with actionable errors. Reject incomplete uploads and do not execute skill content.

## Discovery, delivery and scope

- Synchronize complete shared folders only to `HOME/.agents/skills`, through the generic `agents` destination. Honor account homes and configured discovery homes. Other personal roots remain visible and untouched by automatic delivery. Do not recursively discover projects.
- Register discovered personal metadata automatically. Explicit read/edit uses the owning online computer and the safe original location. No import step or automatic content upload is required. Keep local revisions and operation metadata outside user skill files.
- Scan `CODEX_HOME/skills/.system` directly as read-only built-ins. Ordinary `CODEX_HOME/skills` entries are personal, separate from built-ins. System and known plugin sources cannot be edited, shared or deleted. Filesystem discovery does not claim a complete native plugin registry.
- Compare complete folders at same-name collisions, including supporting, binary and hidden files. Equal bytes and executable flags may establish the shared relationship without rewriting files. Differences require explicit resolution. Never infer identity or overwrite a folder from its name alone.
- A rare computer menu can keep a local version, use the shared version or use its current local version everywhere. Check both shared and local revisions. Keeping local creates a durable same-name exception without duplicating or renaming its folder. Exceptions survive restart, reconnect, shared updates, stop-sharing and shared deletion until explicitly changed.
- Stop-sharing is separate from deletion. The owner explicitly chooses keep on all computers or keep on one named paired computer. Persist this intent for offline computers. Retain independent local files on chosen computers; remove only clean owned shared installations elsewhere. Dirty or unsent content blocks removal until the owner keeps it locally or otherwise resolves it. Existing local exceptions survive.
- Track exact owned paths and preserve external edits. Delivery uses owned copies at the shared destination. Staging, recovery journals and retained revisions protect interrupted operations; file application does not prove a coding agent has reloaded a running session.
- Migration v008 adds sharing-policy metadata and retains old selections and observations as evidence. Shared installations within the one synchronization destination transfer their ownership metadata to the generic target. Before changing shared caches, relinquish other legacy per-agent installations in place, materializing links into independent copies. Do not destructively clean up other discovery roots. Historical imported copies retain distinct IDs and provenance when their contents differ; do not guess a merge.
- Upgrade all paired companions together. Old companions still understand the obsolete per-target workflow and must not run alongside the new automatic workflow.

## Auth and device authority

- Single-user password login with proper password hashing, Secure/HttpOnly session cookie, CSRF defense, throttling, expiry and logout.
- Initial account setup uses a console/local bootstrap secret or equivalent controlled flow. No unauthenticated first-visitor takeover.
- HTTPS through existing reverse proxy or documented TLS configuration. Trust forwarded headers only from configured proxies.
- Pairing uses a short-lived one-use challenge approved by the signed-in owner. Pending devices get no library data. A short display code is not the only secret.
- Separate revocable device credentials with protected local storage. Devices can operate on their own inventory/queue/deployments and permitted shared-sync changes, not administrative settings or update-job creation.
- Revocation affects existing connections. Define credential rotation and cleanup.
- Update commands are authenticated, audited fixed operations targeting trusted releases, never arbitrary shell or download URLs.
- Redact credentials, skill bodies and local-only content from logs. No tokens in installer URLs or command history.

## Notifications and status

- All enrolled Windows computers notify while their signed-in user's tray is running, respecting OS quiet hours/settings.
- Tray IPC is restricted to the enrolled user or uses narrow credentials. No unauthenticated localhost control endpoint.
- Group batches and deduplicate replay. Retain a per-device notification cursor. When a tray returns after logout/offline time, deliver one catch-up summary for missed relevant changes plus unresolved failures/conflicts, rather than flooding old individual success toasts. The dashboard retains the detailed history.
- Web editor saves use inline feedback. External shared edits produce grouped native notifications; conflicts/failures notify regardless of origin.
- Keep pending, syncing, applied, offline, conflict and failed states accurate. Include source machine and revision in details. Never imply offline targets have applied changes.
- Local-only edits appear in owner-device activity without broadcasting their contents.

## Visual contract

The owner chose the Stage 05B Studio design over the original dark terminal style. Use the existing cream paper, ink text, warm accent, serif headings and sidebar patterns. Light is the default; dark follows the OS preference. No title eyebrows: no small uppercase category label above a heading. No promotional hero, paragraphs on every card, decorative metrics, ornamental gradients/glows or excessive rounded containers.

Compact navigation, searchable library rows, focused skill editor/details, clear computer delivery status and contextual scope actions. Useful empty states with one action. Secondary explanation belongs in details/contextual help. Labels are short; errors are actionable; protocol jargon stays out of ordinary flows.

Keyboard access, visible focus, contrast, accessible icon labels/tooltips, reduced motion and narrow-screen usability are required. Remote revision arrival never silently replaces an unsaved editor buffer. Preview is optional to display.

## Installation and updates

- Linux hosted scripts detect OS/architecture, verify/download a versioned release, install to an appropriate user-owned location, register lifecycle and guide pairing. Windows moves from a complete temporary script bundle to native installation and graphical first-run pairing in Stage 10, without requiring separately installed PowerShell.
- Windows uses an enrolled-user background agent separate from the tray. The signed MSIX starts the tray at sign-in, and an on-demand Task Scheduler task runs updates. Test/document actual behavior; do not promise logout survival unless verified. Linux normally uses user systemd with authorized lingering setup, including headless SSH pairing. A Linux companion can explicitly opt into root-owned system scope with `--allow-root` when root owns the personal coding-agent home. Server installation remains unprivileged; Windows LocalSystem sync is unsupported.
- Stage 10A follows native installation and precedes Stage 11. Modernize only the pairing and local status/preferences UI. Preserve the visible Start at sign-in choice, current-user authority, separate agent, notifications, retained roots and native updates. Target Windows 11; Windows 10 is explicitly out of scope per the 2026-11-21 owner decision. Windows owns the install dialog; the dashboard owns skill management. XAML/native packaging stays in Windows jobs, with real desktop acceptance reported separately from portable tests.
- Stage 09 keeps `pnpm dev` as startup and adds `pnpm dev:packages` for explicit rebuilds. The Development server hosts locally built companion assets through the API and the dashboard uses a reachable LAN address. Development HTTP and trust require explicit development configuration; production retains HTTPS, trusted signing and pairing approval. Private development keys stay in ignored local state. Display only actually available packages, report stale builds and show a server-driven `DEV` pill above sign-out.
- Reinstall is idempotent and preserves identity/settings. Uninstall preserves skills by default; owned links can be removed without deleting targets. Define credential revocation separately.
- The hosted Linux bootstrap has an explicit server-install mode with controlled account bootstrap and systemd registration. Server configuration/backup is separate from client enrollment. Document required TLS/storage inputs, database migrations and consistent snapshot restore. The server's own personal skills use a normal client.
- Stage 11 provides the Docker/Compose server path with persistent complete storage, non-root execution, bootstrap-secret handling, health checks and documented HTTPS/proxy configuration. Test restart, recreation, upgrade, backup and restore; preserve the historical-restore authority/client recovery policy. The container does not host native companions or replace host skill access.
- Windows x64 and Linux x64 minimum. Unsupported architectures get honest errors; arm64 only if built/validated.
- Signed manifest binds version/platform/architecture/hash/protocol compatibility to an embedded verification key. An unsigned checksum from the same server is not authenticity. Test keys remain fixtures; production private keys never enter Git. Document key rotation/revocation.
- Updater verifies, stages, quiesces, backs up, switches, restarts, checks health and rolls back. Handle file locks, interrupted/repeated jobs, power loss, offline clients and single-updater locking.
- Preserve offline edits, identity and outbox. Binary rollback must respect local schema compatibility; avoid irreversible migrations in automatic client updates.
- Dashboard updates device clients only. Server self-update is out of scope; document server upgrade/rollback.
- Stage 12 adds one pnpm command initiating cross-platform CI for native packages and the server image. GitHub Releases and GHCR are the production distribution hosts. Validate prereleases before stable release, reject duplicate/dirty/development publication input and keep signing secrets external. Implement/test publication tooling with fixtures and dry runs; actual remote publication still requires explicit authorization.

## Validation

Use meaningful .NET unit/integration tests, frontend behavior tests, Playwright and temporary filesystem/process tests. Prioritize authentication, ownership, conflicts, interruption recovery and data preservation. Avoid tests that merely mirror implementation.

Windows/Linux CI matrix. Distinguish process tests from real native notifications, lifecycle registration and physical multi-machine tests. Mark unavailable checks unverified, never passed. Each stage reports outcome, PR, tests and material limits.
