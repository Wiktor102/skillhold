# Stage 12: public release publishing

Read ../SHARED-BRIEF.md, ../PROGRESS.md, ../versioning.md and ../REVIEW-CHECKLIST.md.
Read the Stage 11 handoff when available, ../stage10a-windows.md,
../stage07-updates.md and ../../../operations/release-checklist.md.
Include the Windows companion UI in native acceptance and carry forward the
open checks in PROGRESS.md.
Verify dependency commits and selected source/version before building.

## Outcome

One pnpm command initiates a verified cross-platform release workflow. GitHub
Releases hosts native companion installers/packages and signed release metadata;
GitHub Container Registry hosts the versioned API/dashboard image. The running
Skillhold server remains the sole live sync authority.

## Work

- Add one documented pnpm release command that validates a clean source commit and product version, then initiates cross-platform CI. It must not require Windows and Linux build/signing toolchains on the caller's machine. Provide a useful dry-run/validation mode.
- Build/test/sign Linux shell-distributed companions and the Stage 10 native Windows installer/packages with the Stage 10A UI, and build the Stage 11 server image. Derive versions, protocol metadata and image labels from the authoritative source.
- Publish a versioned GitHub release with complete standalone installers, companion packages, manifest, signature and operator-facing release notes. Publish the matching versioned server image to GHCR and provide Compose deployment guidance.
- Use protected CI secrets for release-manifest keys and Windows signing credentials. Document minimum permissions, required signing/trust setup and key rotation. Never commit secrets or publish fixture keys as production trust.
- Adapt install and update catalog/download handling to GitHub release asset URLs. Resolve an explicit immutable release for updates, constrain trusted download origins and retain signature/hash/protocol/platform verification. Latest installation links must resolve a coherent version before fetching its files.
- Make production Devices downloads and commands use GitHub-hosted assets with the app's configured public server address. The production API need not mirror release assets. Retain Stage 09 local API downloads for development.
- Enforce ../versioning.md across tags, assemblies, Windows package mappings, manifests and container tags. Reject dirty/development input, conflicting versions and attempts to overwrite existing release bytes. Define interrupted publication recovery without replacing an existing asset under the same version.
- Publish `rc` versions as GitHub prereleases and keep them out of automatic stable selection. Validate a prerelease through native installation, pairing/update and Docker deployment before a stable release.
- Keep server upgrades operator-controlled. Dashboard updates target native device companions, not its own container.
- Provide a release runbook/checklist with exact command usage, CI status handling, signing inputs, verification, failure recovery and rollback limits. Carry forward unresolved native acceptance gates rather than declaring readiness from artifact creation alone.
- Implement and test the workflow using fixtures, dry runs and disposable outputs. Actual GitHub/GHCR publication requires explicit user authorization; this implementation task alone does not authorize publication.

## Delegation

Use `gpt-6.1-sol-low` workers with disjoint ownership for release CLI/CI,
GitHub asset/catalog integration and dashboard/runbook updates. The coordinator
owns release trust and version consistency, inspects artifact inventories and
permissions, and independently runs the acceptance checks. Do not run concurrent
publication or signing against the same release.

## Acceptance

Dry-run the single command and exercise CI-equivalent Windows/Linux/image build
paths. Validate matching versions, complete installer bundles, manifest hashes
and signatures, production rejection of development trust, prerelease filtering,
duplicate-version refusal and interrupted-publication behavior. No dry run may
publish assets or mutate a remote release.

Use disposable signed artifacts to demonstrate native install/update and Docker
deployment from the release layout. With explicit authorization and configured
production inputs, verify an actual prerelease before stable publication.
Without them, finish the implementation and record public publication/production
signing as unverified. Native Windows desktop and Linux systemd gates still need
their own evidence; CI build success does not close them.

## Finish

Open the stage PR, update ../PROGRESS.md and write ../handoffs/12.md with exact
base/parent relationship, command/workflow details, artifact inventory, version
and trust validation, dry-run results and remaining publication inputs. State
whether anything was actually published. Do not merge, publish, deploy or update
real devices without explicit authorization.
