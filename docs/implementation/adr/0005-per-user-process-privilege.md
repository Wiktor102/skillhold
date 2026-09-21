# ADR-0005: Per-user process privilege

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

The agent reads and writes a signed-in user's personal skill directories. Running that process as root or LocalSystem would widen the damage from a bad path, a compromised skill, or a programming error. It would also make file ownership surprising and encourage the service to access project or other-user data.

## Decision

Normal client sync runs as the enrolled user. Linux uses a user systemd service, with lingering enabled only through an explicit, authorized setup. Windows uses an enrolled-user background agent supervised by Task Scheduler. The interactive tray is a separate process and does not own syncing. The server can run as a dedicated native service identity, but it is not the user's client and does not use that identity to reach arbitrary home directories.

Installation may require elevation to register a service or task. The long-running sync process does not elevate, store an account password, or switch to root or LocalSystem for convenience. Device credentials are stored using the platform's protected user storage where available, with restrictive permissions as a fallback.

Target discovery is limited to configured personal roots. A missing permission, unsupported link mode, or shared path is reported as an actionable capability or deployment error. The agent never compensates by recursively scanning arbitrary projects.

## Consequences

- Skill files retain the enrolling user's ownership.
- Operation after logout is not promised for an ordinary Windows user until Task Scheduler behavior has been tested and explicitly supported.
- Some target directories will need a user-approved path override or copy fallback.
- Server installation and client enrollment remain separate operations.

## Checks for later stages

Stage 06 must verify actual Task Scheduler and user systemd lifecycle behavior. Stage 04 must test restrictive permissions, symlink and junction access, custom roots, and a normal-user failure path. Any requirement for fully logged-out Windows operation needs a separate service-identity ADR.
