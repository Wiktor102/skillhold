# Stage 11: Docker self-hosting

Read ../SHARED-BRIEF.md, ../PROGRESS.md, ../versioning.md, ../REVIEW-CHECKLIST.md
and ../handoffs/10.md plus ../handoffs/10a.md. Stage 10A precedes this stage.
Read ../handoffs/08.md and the existing operations runbook
for backup, historical restore and authority recovery. Verify dependency commits.

## Outcome

A documented Compose deployment hosts the production API and built dashboard
without installing Node or .NET on the host. Companions remain native programs
on each user's computer, installed and managed through dashboard guidance.

## Work

- Build a versioned server image containing ASP.NET and the built dashboard. Use a reproducible multi-stage build with pinned toolchains and non-root runtime execution. Do not include the companion, tray or host skill directories in the server container.
- Provide a ready-to-use Compose configuration with persistent data volumes, required configuration and health/readiness checks. Cover SQLite, canonical/revision files and every staging/quarantine root required by backup and recovery.
- Provide controlled bootstrap-secret setup using a protected file or supported Compose secret. Document first account setup and secret cleanup/rotation without placing credentials in an image, committed configuration or logs.
- Document domain/HTTPS reverse-proxy setup, configured public server address, ports and explicit trusted-proxy forwarding. Keep production HTTPS requirements and download/pairing commands accurate behind the proxy.
- Document the hosting sequence: obtain Compose configuration, configure domain/storage/setup secret, run `docker compose up -d`, then complete dashboard setup. Distinguish the server host from native companion enrollment.
- Test non-root volume ownership and graceful shutdown. Container recreation must preserve account/device authority, library/history, selections and pending work.
- Adapt backup/restore operations to the container deployment without weakening the stopped-server requirement. Document protected historical restore, stale-client cursors, pending-edit export and fresh re-enrollment where required by the existing policy.
- Provide explicit image-version upgrades, migration compatibility, recovery and rollback limits. Preserve existing native server deployment as a supported documented option; do not change its behavior casually.
- Document how the server host can run a separate native companion if it needs to manage that host's personal skills.
- Build/test images locally and in CI. Prepare version labels and image naming for Stage 12; registry publication remains later work.

## Delegation

Use `gpt-6.1-sol-low` workers with disjoint ownership for Docker/Compose builds,
deployment/health/configuration tests and operations documentation. The
coordinator owns persistence/migration boundaries and recovery policy, inspects
the image and final configuration, and runs disposable deployment acceptance.

## Acceptance

In a disposable Docker environment, deploy from fresh volumes, perform controlled
account setup, log in and pair a native client. Verify real sync through the
documented proxy/address configuration. No Node/.NET install on the runtime host
is required.

Restart and recreate containers while verifying persistent bytes, history,
identity and device state. Exercise graceful stop, image upgrade, migration
failure/recovery and documented rollback limits. Back up the stopped server,
restore to fresh volumes and demonstrate the existing authority/client recovery
procedure. Check non-root ownership, secret handling and health behavior. Record
unavailable Docker/TLS/native checks rather than substitute mocked success.

## Finish

Open the stage PR, update ../PROGRESS.md and write ../handoffs/11.md with exact
base/parent relationship, deployment commands, volume/configuration contract,
backup/upgrade evidence and remaining production inputs. Do not push an image,
deploy to a real host or publish without explicit authorization.
