# Messages for fresh coordinating agents

Open each agent in the target repository. For stage 00, attach this pack or give its accessible directory. Stage 00 commits the pack to docs/implementation; subsequent agents obtain it through Git.

## Stage 00

Implement stage 00 of the supplied skills-sync implementation pack. Read SHARED-BRIEF.md and prompts/00-foundation.md first. Copy the pack into docs/implementation as directed. Carry this stage through coding, tests, coordinator review, handoff and a PR when a remote is configured. Use your own model for coordination/review and delegate substantive coding to `gpt-6.1-sol-low` subagents. Use `gpt-6-luna-xhigh` only for simple, bounded tasks. Preserve unrelated work. Do not implement later stages, merge, publish releases or install into my real skill directories. Minimal modern dark dashboard, custom CSS, no title eyebrows or filler copy.

## Stage 01

Implement docs/implementation/prompts/01-server-auth.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/00.md under docs/implementation first. Follow the shared `gpt-6.1-sol-low` delegation, worktree, review, PR and handoff workflow. Verify predecessor commits. Finish this stage only. Do not merge or deploy to real machines.

## Stage 02

Implement docs/implementation/prompts/02-library-revisions.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/01.md under docs/implementation first. The main agent coordinates/reviews; `gpt-6.1-sol-low` workers implement substantive code. Follow the shared worktree/PR workflow. Complete and validate this stage, preserve unrelated work and write the handoff.

## Stage 02B

Implement docs/implementation/prompts/02b-skillhold-identity.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/02.md under docs/implementation first. Use `gpt-6.1-sol-low` workers with disjoint ownership; the coordinator owns shared contracts and migration integration. Migrate the full product identity to Skillhold while preserving Stage 02 data and credentials. Finish the PR and handoffs/02b.md before Stage 03. Do not rename the remote repository or claim a domain or trademark.

## Stage 03

Implement docs/implementation/prompts/03-device-sync.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/02b.md under docs/implementation first. Follow `gpt-6.1-sol-low` delegation and the PR workflow. Prioritize durable sync, offline edits, conflicts and data preservation. Use real temporary filesystem/process tests. Finish this stage and its handoff; do not touch actual user skill folders.

## Stage 04

Implement docs/implementation/prompts/04-agent-deployment.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/03.md under docs/implementation first. Delegate substantive implementation to `gpt-6.1-sol-low`; coordinate and review. Verify current discovery paths from authoritative sources. Use temporary homes and owned fixtures. Finish the stage PR/handoff without adopting or modifying real skills.

## Stage 05

Implement docs/implementation/prompts/05-dashboard-editor.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/04.md under docs/implementation first. Use `gpt-6.1-sol-low` coding workers and main-agent coordination/review. Finish the real API-backed dashboard/editor and verify in a browser. Preserve the visual system: minimal modern dark style, custom CSS, no title eyebrows or unnecessary text. Complete this stage PR and handoff only.

## Stage 06

Implement docs/implementation/prompts/06-installation-notifications.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/05.md under docs/implementation first. Use `gpt-6.1-sol-low` workers and main-agent coordination/review. Build hosted installers, lifecycle and all-Windows notifications. Test disposable installs only. Do not publish or install on real machines. Report native-platform coverage truthfully and create the PR/handoff.

## Stage 07

Implement docs/implementation/prompts/07-remote-updates.md. Read SHARED-BRIEF.md, PROGRESS.md and handoffs/06.md under docs/implementation first. Use `gpt-6.1-sol-low` workers and main-agent integration/review. Deliver Update selected devices, signed artifacts, recovery and rollback. Test real test-process replacement, not only mocked jobs. Do not publish releases or update real devices. Finish the PR/handoff.

## Stage 08

Implement docs/implementation/prompts/08-release-acceptance.md. Read SHARED-BRIEF.md, REVIEW-CHECKLIST.md, PROGRESS.md and all handoffs under docs/implementation first. Use `gpt-6.1-sol-low` workers for audits and fixes; simple, bounded tasks may use `gpt-6-luna-xhigh`. The main agent owns acceptance/review. Validate available Windows/Linux environments, fix defects, document unverified real-machine checks and prepare a release-candidate PR/runbook. Do not claim unavailable checks passed. Do not publish, merge or deploy without explicit instruction.

## Stage 09

Implement docs/implementation/prompts/09-local-development.md. Read SHARED-BRIEF.md, PROGRESS.md, versioning.md, REVIEW-CHECKLIST.md and handoffs/08.md under docs/implementation first. Verify the Stage 08 base and intervening fixes. Use `gpt-6.1-sol-low` coding workers and coordinator review/acceptance. Deliver one-command development startup, locally hosted companion downloads, explicit development trust/HTTP, reachable-address onboarding and the server-driven DEV pill. Keep the Windows script bundle temporary and platform availability honest. Finish the stage PR and handoffs/09.md only; retain unresolved native gates. Do not publish or install on real machines.

## Stage 10

Implement docs/implementation/prompts/10-windows-installation.md. Read SHARED-BRIEF.md, PROGRESS.md, versioning.md, REVIEW-CHECKLIST.md and handoffs/09.md, plus the installation/update decisions and native gates in handoffs/06.md through handoffs/08.md. Use `gpt-6.1-sol-low` workers. Validate MSIX first, choose MSI only if concrete limitations require it, and record the package decision before dependent implementation. Deliver native installation without a PowerShell prerequisite, graphical first-run pairing, per-user agent/tray lifecycle, preserved data and adapted updates. Finish the stage PR/handoffs/10.md with honest Windows evidence. Do not publish or alter trust on real machines.

## Stage 10A

Implement docs/implementation/prompts/10a-windows-ui.md after Stage 10 and before Stage 11. Read SHARED-BRIEF.md, PROGRESS.md, REVIEW-CHECKLIST.md, versioning.md, handoffs/10.md and Windows ADRs 0005/0007/0010/0011; retain native gates from handoffs/06.md through handoffs/09.md. Verify the merged Stage 10 head and visible Start at sign-in behavior. Use `gpt-6.1-sol-low` workers with disjoint ownership. First settle the bounded WinUI 3/tray/lifetime decision, then migrate only pairing and local status/preferences. Target Windows 11 (Windows 10 out of scope), separate agent, protected credentials, same-user IPC, notifications/cold activation, custom roots and native MSIX updates. The web dashboard owns skill management; Windows owns the install dialog. Keep XAML builds in Windows jobs and record actual disposable desktop evidence separately from portable tests. Finish the stage PR/handoffs/10a.md with unavailable checks unverified. Do not publish, alter real-system trust, enroll real devices or touch real skill folders.

## Stage 11

Implement docs/implementation/prompts/11-docker-hosting.md after Stage 10A. Read SHARED-BRIEF.md, PROGRESS.md, versioning.md, REVIEW-CHECKLIST.md, handoffs/10.md, handoffs/10a.md and the backup/restore policy in handoffs/08.md and operations/runbook.md. Use `gpt-6.1-sol-low` workers and coordinator review/acceptance. Package only the API and dashboard in a non-root server image; native companions remain on their computers. Deliver Compose setup, persistent storage, controlled bootstrap, health checks, HTTPS guidance and tested upgrade/backup/restore. Finish the stage PR/handoffs/11.md. Do not push images or deploy to real hosts.

## Stage 12

Implement docs/implementation/prompts/12-release-publishing.md. Read SHARED-BRIEF.md, PROGRESS.md, versioning.md, REVIEW-CHECKLIST.md, handoffs/09.md, handoffs/10.md, handoffs/10a.md, handoffs/11.md and remaining Stage 08 release gates. Use `gpt-6.1-sol-low` workers and coordinator trust/version review. Deliver one pnpm command initiating cross-platform CI, signed native companions on GitHub Releases, the server image on GHCR and production dashboard download/update integration. Validate with dry runs and disposable artifacts, reject duplicate versions, and keep signing secrets external. Finish the stage PR/handoffs/12.md. Actual prerelease/stable publication, deployment and real-device updates require explicit authorization.
