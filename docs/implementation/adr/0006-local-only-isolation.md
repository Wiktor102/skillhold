# ADR-0006: Local-only skill isolation

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

Some skills are personal to one machine. They may contain local paths, credentials, company material, or experiments that must not enter the shared library. The dashboard still needs to show enough inventory and status for the owner to manage those skills.

## Decision

Every skill record carries an explicit scope. A local-only skill is owned by exactly one device and remains in that device's personal root or managed local cache. The server may retain non-content metadata needed for the owner's inventory and desired state, but it never stores the skill bytes in a shared revision, shared backup, routine event, or other device's cache.

Reading or editing local-only content through the dashboard is an explicit, authenticated request to the owning online device. The request is bounded, owner-authorized, and unavailable while that device is offline. Responses and logs redact content and credentials. Local edits update owner-device metadata only.

Promotion is a separate, visible action. It validates and copies the current local snapshot into a new shared skill identity or an explicitly selected shared identity, with provenance recorded. It does not silently turn a local path into a shared path.

## Consequences

- A device can use local skills with several coding agents without broadcasting their contents.
- Inventory can be stale or unavailable when the owner device is offline, and the UI must say so.
- Backup and restore do not recover local-only bytes unless the device's own backup policy includes them.
- Server-mediated local editing needs strict authorization, size limits, and timeouts.

## Checks for later stages

Stages 03 and 04 must prove that local-only bytes never appear in another device's cache, shared snapshot, event payload, or routine log. Stage 05 must make read/edit and promotion distinct actions. Stage 08 must inspect backup contents for accidental local-only data.
