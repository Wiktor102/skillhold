# ADR-0009: Event schema strategy

- Status: Accepted for the MVP
- Date: 2026-09-21

## Context

SignalR gives clients timely information but can drop, duplicate, or reorder messages across reconnects. Consumers need a stable envelope and a way to validate event changes without treating a live connection as a durable queue.

## Decision

Events use checked-in JSON Schema 2020-12 documents under `packages/contracts/Events`. Each event has an event ID, protocol version, kind, occurrence time, and operation ID. Resource-specific IDs are optional by kind. The schema forbids undeclared properties unless a versioned event explicitly permits extensions. Event payloads never contain skill bodies, local-only bytes, credentials, or arbitrary file paths.

The server persists enough activity and cursor state for a client to reconcile after reconnect. SignalR publishes an event as a prompt to fetch current state. Clients deduplicate by event ID, tolerate out-of-order delivery, and run a cursor or revision reconciliation when a gap is suspected. An unknown event kind is ignored with a metric and followed by reconciliation, not treated as proof that state is current.

Adding an optional property is a compatible schema change. A changed meaning, required property, or incompatible enum gets a new event version or kind. Producers validate payloads before publication. Consumer fixtures cover duplicates, reordering, missing optional fields, and unknown future fields. CI validates all schemas and the checked-in fixtures.

## Consequences

- Live notifications stay fast without carrying correctness responsibility.
- Event IDs and cursors become durable data that need retention rules.
- Event names and schemas require review like API changes.
- A client may show a delayed status after a dropped event, but a reconnect reconciliation can repair it.

## Checks for later stages

Stage 03 must test dropped, duplicate, and out-of-order events against a real server and two clients. Stage 05 must invalidate and refetch query data without overwriting a dirty editor buffer. Stage 06 must group catch-up notifications from durable activity rather than replaying every old success toast.
