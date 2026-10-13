# Contracts

This project owns domain contracts shared by the server and agents. Stable IDs are values, not names or filesystem paths. Shared and local-only skills use the same `SkillId` shape but always carry an explicit `SkillScope`.

Transport DTOs live in `Transport/`. Persistence records must stay in their owning project and map explicitly to these contracts. The server's OpenAPI build writes the versioned HTTP document under `openapi/`; `packages/api-client` turns that document into the committed TypeScript client.

Event payloads use checked-in JSON Schema under `Events/`. All current event records carry an event ID; library and deployment prompts also carry a protocol version. `pnpm contracts:check` compiles every schema and checks representative synthetic C# record serialization. It does not validate actual server emission or cover every event kind. The activity schema has no current producer and is reported as schema-only. See [ADR-0009](../../docs/implementation/adr/0009-event-schema-strategy.md) for the exact envelopes and compatibility rules.
