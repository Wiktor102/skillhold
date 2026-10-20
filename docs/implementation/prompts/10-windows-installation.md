# Stage 10: native Windows installation

Read ../SHARED-BRIEF.md, ../PROGRESS.md, ../versioning.md, ../REVIEW-CHECKLIST.md
and ../handoffs/09.md. Revisit ../handoffs/06.md, ../handoffs/07.md and the native
gates in ../handoffs/08.md. Verify dependency commits.

## Outcome

Windows users download and double-click a native installer, enter their server
address and approve pairing in the dashboard. They do not need to install
PowerShell. Linux retains its shell installer and headless flow.

## Work

- Validate MSIX first using a working packaged agent/tray prototype. Check personal skill-folder access, copy/link ownership, current-user credential protection, secure IPC, notifications, startup and data preservation. Consult current Microsoft documentation and record evidence.
- Choose MSIX if these requirements work cleanly. Use MSI if concrete MSIX limitations prevent them. Record the decision and findings in an ADR; do not ship two competing primary Windows installation paths.
- Preserve separate agent and tray processes. Closing the tray must leave syncing active. Implement lifecycle/startup registration for the chosen package model and show useful status when startup is disabled.
- Provide graphical first-run server-address entry and pairing-code guidance. Validate HTTPS in production, support Stage 09's explicit development HTTP/trust path, and allow approval on another device without embedding credentials in downloads.
- Adapt the Stage 07 updater and dashboard job reporting to the chosen package model. For MSIX, use supported package replacement mechanisms rather than swapping protected package files. Preserve fixed trusted operations, durable progress and honest recovery/rollback limits.
- Store enrollment, pending edits and recoverable state outside replaceable package binaries. Verify upgrade, repair and uninstall behavior, including retained data access and credential protection. Preserve skill folders and unmanaged content by default.
- Define separate development and production package signing. Document any development certificate-trust step and keep private material outside Git. Platform signing supplements the signed release manifest; it does not silently replace its trust policy.
- Implement the numeric Windows package-version mapping required by ../versioning.md. Test development, release-candidate and stable upgrade ordering and retain the full product version for display.
- Replace the ordinary Windows script instructions in Devices with native downloads and first-run guidance. Keep advanced CLI operations if useful; ordinary installation must not depend on PowerShell 7.
- Isolate Windows packaging/build/test jobs from portable Linux jobs. Report unsupported architectures and signing prerequisites accurately.
- Keep fully logged-out Windows sync unsupported unless deliberately designed and verified. Do not use stored account passwords or LocalSystem to bypass lifecycle constraints.

## Delegation

Use `gpt-6.1-sol-low` workers for the bounded MSIX feasibility investigation,
Windows lifecycle/first-run UI, and installer/update tests, with disjoint
ownership or worktrees. Finish the package-format decision before dependent
implementation. The coordinator owns trust/version contracts and update-state
integration, reviews the combined diff and runs acceptance.

## Acceptance

On disposable Windows accounts or VMs, verify native installation without
PowerShell 7, first-run pairing, server sync, startup enable/disable, session
restart, tray closure and notifications. Test repeat install, repair, version
upgrade, interrupted/failed update, locked files, recovery and uninstall with
enrollment, private files, pending edits and owned/unmanaged skill data checked.

Verify package signing/trust rejection and version ordering. Linux onboarding
must still work. CI package/process tests do not establish interactive desktop
or session behavior. Leave unavailable native checks unverified, preserve
Stage 08 gates, and report any package-model limit affecting automatic rollback.

## Finish

Open the stage PR, update ../PROGRESS.md and write ../handoffs/10.md with exact
base/parent relationship, chosen format/ADR, lifecycle and update behavior,
version mapping, signing prerequisites and real Windows evidence. Do not publish
packages, trust certificates on real user systems or enroll real devices without
explicit authorization.

Stage 10A follows with the bounded pairing and status/preferences UI migration
in [10a-windows-ui.md](10a-windows-ui.md), before Stage 11 Docker hosting.
