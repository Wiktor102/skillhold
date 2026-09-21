# ADR-0008: Protocol negotiation, bootstrap, and API generation

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

The server and clients will not always be upgraded together. They need to reject an unsupported protocol explicitly, while the web client needs types that match the server's HTTP contract. Persistence records and transport DTOs also have different compatibility concerns.

## Decision

The unauthenticated `GET /api/bootstrap` response contains only server version, supported protocol range, preferred protocol, and non-sensitive capabilities. It does not return account data or skill content. A client compares that range with its own range, chooses the highest compatible version, and sends it on later requests in `X-SkillSync-Protocol`. A request with no overlap receives a machine-readable incompatibility error and HTTP 426. The server does not guess a version from a missing header.

The server owns transport DTOs and emits a versioned OpenAPI document as part of the build. `packages/api-client` generates TypeScript types from that document. Generated files carry a header and are never hand-edited. `pnpm api:generate` writes them, while `pnpm api:check` regenerates in memory and fails on drift. Persistence records map explicitly to transport contracts so a database rename does not silently change the wire format.

Adding an optional field or capability is compatible when old clients can ignore it. Changing the meaning or required shape of an existing field requires a new protocol version or endpoint contract. Stable error codes identify retryable, conflict, authorization, and incompatibility outcomes.

## Consequences

- A client can report a clear upgrade requirement before attempting a sync.
- The committed OpenAPI document and generated TypeScript add a reviewable contract diff.
- A build needs the .NET and Node toolchains when refreshing API types.
- Bootstrap must stay small and safe to expose before login.

## Checks for later stages

Stage 00 CI must run the API drift check. Stages 01 and 03 must test no-overlap, retryable errors, stale revision errors, and duplicate operation IDs. Stage 07 must use the protocol range when deciding whether an update is safe.
