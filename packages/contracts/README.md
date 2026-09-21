# Contracts

This project owns domain contracts shared by the server and agents. Stable IDs are values, not names or filesystem paths. Shared and local-only skills use the same `SkillId` shape but always carry an explicit `SkillScope`.

Transport DTOs live in `Transport/`. Persistence records must stay in their owning project and map explicitly to these contracts. The server's OpenAPI build writes the versioned HTTP document under `openapi/`; `packages/api-client` turns that document into the committed TypeScript client.

Event payloads use checked-in JSON Schema under `Events/`. Events include an event ID for deduplication and a protocol version. CI validates schemas before later stages add producers or consumers.
