# Skillhold implementation pack

Sequential stages, each runnable by a fresh coordinating agent. Stages 09 through 12, including Stage 10A, extend the original implementation pack with development onboarding, native Windows installation, a modern companion UI, Docker hosting and public release tooling. Saving these plans does not implement or publish them.

## Start here

1. Open the Git repository where you want the app built. Skillhold is the chosen product name. Stage 02B migrates the earlier SkillSync working identity before durable clients are built.
2. Give the first agent SHARED-BRIEF.md and prompts/00-foundation.md, or paste the stage 00 message in LAUNCH-PROMPTS.md. Stage 00 copies this pack into docs/implementation/.
3. Review and merge its PR. Start a fresh agent with the next stage message. The committed brief and handoffs provide context.
4. Continue through stage 12. Each coordinator delegates substantive coding to `gpt-6.1-sol-low` and owns integration, review and acceptance. Use `gpt-6-luna-xhigh` only for simple, bounded tasks.

Stage 10 is merged in [PR #23](https://github.com/Wiktor102/skills-sync/pull/23), with local acceptance and final independent review passed. [Stage 10A companion UI](prompts/10a-windows-ui.md) is next, planned and not implemented, followed by Stage 11 Docker hosting and Stage 12 release publishing. Each implementation stage gets a separate sequential PR. Read [PROGRESS.md](PROGRESS.md) and [handoffs/10.md](handoffs/10.md), verify the actual base and intervening fixes, then use the matching launch message. Native acceptance gates remain open until evidence closes them. Current procedures live in the [development guide](../development.md) and [operations runbook](../../operations/runbook.md).

If `gpt-6.1-sol-low` is unavailable for substantive work, report that rather than silently substituting another model.

## Stages

| Stage                                    | Deliverable                                                              | Depends on |
| ---------------------------------------- | ------------------------------------------------------------------------ | ---------- |
| 00                                       | Monorepo, contracts, CI, architecture and visual foundations             | None       |
| 01                                       | Server persistence, browser login, pairing and revocation                | 00         |
| 02                                       | Canonical library, imports, revisions, history and filesystem ingestion  | 01         |
| 02B                                      | Skillhold identity migration and Stage 02 data compatibility             | 02         |
| 03                                       | Cross-platform agent and durable bidirectional synchronization           | 02B        |
| 04                                       | Coding-agent adapters and machine-local personal skills                  | 03         |
| 05                                       | Complete dark dashboard and Markdown editor                              | 04         |
| 06                                       | Hosted installation, background lifecycle and Windows notifications      | 05         |
| 07                                       | Signed releases and dashboard-triggered client updates                   | 06         |
| 08                                       | Cross-platform acceptance, recovery, documentation and release candidate | 07         |
| [09](prompts/09-local-development.md)    | Local development startup, downloads, onboarding and DEV identity        | 08         |
| [10](prompts/10-windows-installation.md) | Native Windows installation, first-run pairing and update integration    | 09         |
| [10A](prompts/10a-windows-ui.md)         | Modern native Windows pairing and status/preferences UI                  | 10         |
| [11](prompts/11-docker-hosting.md)       | Docker/Compose API and dashboard self-hosting with recovery              | 10A        |
| [12](prompts/12-release-publishing.md)   | Single-command cross-platform GitHub/GHCR release workflow               | 11         |

Stage 00 establishes a restrained UI shell. Stage 02B gives it a small Skillhold mark; Stage 05 completes the dashboard against real APIs, preserving its visual system.

## PR workflow

Use one branch and worktree per stage. Default to sequential PRs into the default branch. This is easier to hand between independent agents than a long stack.

If the previous passing PR is pending review, the next stage may branch from its exact head and target its branch. Keep at most three unmerged dependent PRs. Record parent PR and commit. When a parent merges, deliberately rebase/retarget, verify the child diff contains only its stage and rerun affected checks. Do not stack on failing work.

Workers use separate worktrees for concurrent edits where practical. The coordinator integrates commits. Never let workers edit the same checkout or shared contracts without explicit ownership. Completed stages get ready-for-review PRs; drafts are for incomplete work.

Opening a stage PR is part of its task. Merging, publishing releases, deploying to real computers and changing real skill directories require explicit authorization. Disposable test installations are within implementation scope.

## Decisions already made

- Skillhold is the product identity. Existing SkillSync data needs migration; historical handoffs remain historical. No domain, trademark or repository rename is claimed.
- React, TypeScript, Vite, React Router, TanStack Query, custom CSS/CSS Modules.
- CodeMirror 6 editing; react-markdown, remark-gfm and Shiki preview.
- C#/.NET 10 LTS for server, agent, shared libraries, Windows tray and updater.
- Stage 10A migrates the two WinForms companion windows toward WinUI 3, with a bounded tray/lifetime decision. Keep the separate background agent, Windows 11 target (Windows 10 out of scope) and web-owned skill management.
- ASP.NET Core, SQLite, ordinary files, immutable snapshots, HTTP and SignalR.
- Linux server through existing VPN/LAN, HTTPS and authentication; Docker/Compose becomes the easy self-hosting path in Stage 11.
- Personal/global skills only; machine-local skills supported; project skills excluded.
- Filesystem edits to shared skills auto-sync after stable writes. Competing edits preserve both versions.
- Notifications on all enrolled Windows computers and accurate dashboard status.
- Linux shell installation and native Windows installation guided by the dashboard, plus updates for selected device clients. Stage 10 validates MSIX first and uses MSI if concrete limitations require it.
- GitHub Releases for production companion downloads; GHCR for the versioned server image. GitHub never becomes live sync authority.
- Shared product versioning follows [versioning.md](versioning.md).
- Minimal modern dark interface, concise text and no title eyebrows.

## Defaults to validate

Native Windows uses an enrolled-user StartupTask for the tray, which starts a separate background agent. Native updates use an on-demand current-user Task Scheduler helper; advanced legacy script installations retain their Task Scheduler lifecycle. Linux uses a user systemd service with lingering where authorized. A normal Windows user enrollment does not promise operation after logout or before first login. Native lifecycle evidence remains required. Do not store a Windows account password or switch to LocalSystem for convenience. If fully logged-out Windows operation becomes required, record a separate service-identity decision.

The current native server runs as a systemd service. The Linux bootstrap supports an explicit server-install mode as well as client installation. Stage 11 adds a non-root Docker/Compose deployment for the API and built dashboard, with persistent storage and controlled bootstrap. TLS/domain and storage configuration still need real deployment inputs. Companions run natively outside the server container, including on the server host if it manages personal skills.

Stage 12 uses GitHub Releases for production companion distribution and GHCR for server images. GitHub backup remains optional and separate from live sync authority. MVP browsing means the user's library, local inventory and imports. Public marketplace, project scopes, GitHub OAuth and automatic upstream updates are not required.

## Files

- SHARED-BRIEF.md: requirements and execution instructions for every agent.
- LAUNCH-PROMPTS.md: short messages to paste into fresh agent sessions.
- prompts/: bounded stage tasks with acceptance gates.
- REVIEW-CHECKLIST.md: final coordinator/reviewer checklist.
- versioning.md: product/release/development version convention and platform-mapping ownership.
- ALL-PROMPTS.md: generated attachment convenience copy, not a second editable source. Stage 00 should not commit this duplicate into the app repository.

A handoff assertion is not proof. Inspect code and run the relevant checks.
