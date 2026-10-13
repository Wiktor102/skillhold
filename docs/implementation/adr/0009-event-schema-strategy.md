# ADR-0009: Event schema strategy

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

SignalR prompts can be dropped, duplicated or reordered across reconnects. Event contracts need checks against the payloads that C# records serialize, while durable synchronization continues through HTTP and persisted state.

## Decision

Checked-in JSON Schema 2020-12 documents live under `packages/contracts/Events`. The current producers use three different records rather than a uniform envelope:

- `DeviceAuthorityEvent` contains event ID, event type, device ID and occurrence time.
- `LibrarySyncPrompt` also carries protocol version, kind, skill ID, revision ID and operation ID.
- `DeploymentSyncPrompt` contains event ID, protocol version, device ID and occurrence time. An empty device UUID is used for the server's broadcast deployment prompt.

These schemas forbid undeclared properties. Current producer records have no nullable or optional fields. Payloads carry identifiers and timestamps, without skill bodies, local-only bytes, credentials or arbitrary file paths.

`pnpm contracts:check` compiles every event schema and runs the standalone `tests/contracts/EventPayloadExporter` executable. It serializes representative synthetic instances of the actual event records using web JSON defaults, matching the server's default SignalR camelCase payload serialization. Ajv checks their required properties, types and allowed sample values. The exporter references contracts directly and has no additional package dependencies. It does not exercise server emitters or establish coverage of every emitted kind; a server emitter changed to an unsupported string can pass this DTO serialization check.

`activity-event.schema.json` is a historical schema-only scaffold with no current C# producer. The command compiles it and explicitly reports its schema-only coverage. It does not fabricate activity payloads or claim producer conformance for that schema.

These are build-time contract checks. Producers do not validate JSON Schema at publication time. The checks do not establish consumer handling of duplicates, ordering, missing fields or future extensions. A changed meaning, required property or incompatible enum requires an explicit compatibility decision and schema review.

## Consequences

SignalR remains a prompt to fetch state. Durable correctness depends on persisted operations, cursors and HTTP reconciliation rather than successful notification delivery. Event records, schemas and serializer settings must be reviewed together. Adding a producer or changing its fields requires updating the conformance exporter and its schema.

## Checks for later stages

Dropped, duplicate and out-of-order event handling needs behavioral coverage with a server and clients. Editor refresh must preserve unsaved changes, and notification catch-up must use durable activity rather than replaying old success toasts. Schema conformance alone does not verify these behaviors.
