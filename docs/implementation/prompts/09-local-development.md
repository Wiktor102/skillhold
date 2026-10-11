# Stage 09: local development onboarding

Read ../SHARED-BRIEF.md, ../PROGRESS.md, ../versioning.md, ../REVIEW-CHECKLIST.md
and ../handoffs/08.md. Verify the actual predecessor commits and any intervening
fixes. Stage 08's unresolved native and production gates remain in force.

## Outcome

One development startup command prepares a usable dashboard and downloadable
companions. Another computer can install, pair and sync against the LAN-hosted
development server without a public release host.

## Work

- Keep `pnpm dev` as the entry point after `pnpm restore`. Prepare missing companion packages automatically and retain isolated persistent state under ignored `.dev/`.
- Add `pnpm dev:packages` for explicit rebuilds. Reuse packaging and verification primitives, and create private development signing material automatically in ignored local state. No manual signing-key arguments should be required for the ordinary developer flow.
- Establish the authoritative product-version source and build metadata following ../versioning.md. Record commit, dirty status and package-input fingerprints so repeated dirty edits can be detected.
- Serve development installers, signed manifests and packages through bounded API download routes covered by the Vite proxy. Serve only intended package assets; never expose signing secrets, server data, credentials or arbitrary filesystem paths. Keep this facility restricted to Development mode.
- Add Devices download buttons and complete installation/pairing instructions using a reachable dashboard/server address. When opened through localhost or a loopback address, explain how to use the host's LAN address. Document ports and firewall requirements without silently changing host firewall rules.
- Support local HTTP explicitly for development installers and companion pairing/operation. Development trust must be an explicit choice separate from production HTTPS and embedded production verification keys. Preserve signature/hash verification, pairing approval and owner/device authority. Do not enroll credentials inside downloads or URLs.
- Show a small `DEV` pill directly above sign-out, driven by the server's Development environment. Use the established design and expose development version/source identity and stale-download status without crowding ordinary navigation.
- Keep the Linux shell installer. Provide a complete runnable Windows script bundle or standalone bootstrap, including every required helper, as a temporary flow pending Stage 10. State the current PowerShell prerequisite clearly.
- Offer only built and validated platform artifacts. A Linux host must not claim to produce the native Windows tray or installer; explain Windows build prerequisites and how to supply matching Windows-built packages.
- Preserve pairing, settings, private data and pending edits across repeat installs. Document stopping, repair and uninstall after testing, including data preservation and separate revocation.
- Document headless Linux pairing over SSH, user systemd behavior and authorized lingering. Automatic background operation must report a missing user manager honestly.
- Keep GitHub publishing, Docker hosting and automatic update changes in later stages.

## Delegation

Use `gpt-6.1-sol-low` workers with disjoint ownership for development orchestration
and packaging, installer/lifecycle behavior, and dashboard onboarding. The
coordinator owns version/trust contracts, generated API integration and combined
review, and runs the acceptance checks independently.

## Acceptance

- From restored dependencies and no development packages, `pnpm dev` starts the app and prepares the supported local downloads. A subsequent startup reuses valid packages; source changes show stale downloads and `pnpm dev:packages` refreshes them.
- Download through the dashboard/Vite proxy into disposable user roots, install a self-contained companion, approve its code and verify actual sync and reconnect. Exercise a LAN-reachable address with independently persisted clients; record physical-machine coverage separately.
- Verify development HTTP and trust work only with explicit development configuration. Production rejects development artifacts, keys and HTTP installation/pairing configuration. Invalid signatures and unsafe download paths fail.
- Reinstall preserves identity and pending edits; stop/repair/uninstall preserve skills and unmanaged content.
- Inspect the `DEV` pill and Devices workflows at desktop/narrow widths and verify the pill is absent when the server is not in Development, independent of frontend build mode.
- Test headless Linux startup, logout and lingering on a real user-systemd host when available. A foreground process or unit-file assertion does not close that native gate. Verify the complete temporary Windows flow on Windows when available; otherwise retain an explicit unverified prerequisite.
- Run affected behavior/build/lint/format and API/contract checks, and document honest platform availability.

## Finish

Open the stage PR, update ../PROGRESS.md and write ../handoffs/09.md with exact
base/parent relationship, development commands, trust and version decisions,
package availability, acceptance evidence and remaining native checks. Do not
publish, deploy to real machines or modify personal skill folders without
explicit authorization.
