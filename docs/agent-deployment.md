# Personal skill deployment

The foreground background service now reconciles per-device selections for Codex, Claude Code, Cursor and OpenCode. Start it with the existing `skillhold-agent run` command after pairing. Signed installers provide OS lifecycle registration, including explicit root-owned Linux companion scope; see the [operations runbook](../operations/runbook.md).

The [adapter matrix](implementation/adapter-capabilities.md) records the verified personal paths and provider limits. The service probes configuration directories and executable paths without launching a coding session. It scans personal roots only. `applied` means that Skillhold verified the files or link at the discovery path. It does not mean a running coding agent has reloaded them.

## Configuration

Optional `targets.json` beside `device.json` sets explicit discovery inputs. Use absolute paths. For example, an isolated fixture can use:

```json
{
	"homeDirectory": "/tmp/skillhold-fixture/home",
	"environmentVariables": {},
	"targetRootOverrides": {
		"cursor": "/tmp/skillhold-fixture/home/.cursor/skills"
	},
	"additionalConsumedRoots": {}
}
```

An override does not configure the coding agent. A destination must match a documented root or an entry in `additionalConsumedRoots` that the owner has separately configured and verified for that agent. Unknown destinations report `target_root_unverified`. Nested discovery roots are refused because staging and retained content must stay outside discoverable directories. Restart the background service after changing `targets.json`.

Without this file the service uses its account's home and supported environment overrides. Linux installations record `HOME`, `PATH` and discovery overrides for service startup and later lifecycle operations, including root-owned companions. `SKILLHOLD_TARGET_HOME` replaces ambient discovery with an isolated home for process fixtures. Tests always use temporary homes and never install into real personal skill folders.

A valid lowercase frontmatter `name` becomes the installation folder name. Otherwise Skillhold uses its stable skill ID for providers that permit file application without a matching name. OpenCode requires valid `name` and `description` metadata; its folder must match `name`. Existing folders with the same name are refused, even if their content matches.

## Selection and status APIs

Owner requests use the session cookie and `X-CSRF-Token` for mutations:

- `GET /api/devices/{deviceId}/deployment/` returns target metadata, local inventory, desired selections, observations and last report time.
- `POST /api/devices/{deviceId}/deployment/targets/{targetId}/skills/{skillId}` sets `operationId`, `expectedOperationId`, `scope`, `enabled` and `mode`. Scope is `shared` or `local-only`; mode is `auto`, `link` or `copy`. `expectedOperationId` is null for a new selection. Repeated operations replay their result; stale selections return 409.
- `POST /api/devices/{deviceId}/deployment/local-commands` executes an explicit local `read`, `import`, `edit` or `promote` request while the owning service is online.

Device credentials can report only their own inventory and observations and fetch their own selections and local requests. Desired selections survive server and client restarts. Observations acknowledge the current selection operation and record the actual applied revision. New selections show pending until acknowledged; stale device reports show offline after 90 seconds. Old acknowledgements cannot replace a newer selection.

`DeploymentChanged` is a device-scoped SignalR prompt. The periodic HTTP reconciliation remains authoritative. The service polls explicit local commands once per second between shared reconciliations. A disconnected service cannot receive queued local contents later: relay requests expire after 20 seconds and are not persisted.

## Ownership and edits

Skillhold records each exact owned path, source, skill, revision, operation and installation mode. `auto` and `link` prefer a verified directory link and fall back to a copy if links are unavailable; `copy` always copies. Changing a target's root or skill name still requires ownership checks at both the old and new paths.

The engine stages complete content beside the discovery directory, records a recovery journal, then switches the owned entry. Old copies move to an owner-only sibling quarantine outside the discovery root. Startup recovers interrupted switches. Disabling removes only an owned entry and retains copied bytes, including dirty content. Unmanaged originals are never adopted or deleted automatically.

Edits through links reach the managed source. Copied shared edits enter the durable shared outbox with their deployed base revision and immutable complete bytes. Competing edits produce server conflicts. A matching explicit conflict resolution can replace only the exact conflicted copy; later edits remain protected. Local-only copied edits check their local base revision, and competing local copies report conflicts without uploading either version.

Quarantines and old local revisions have no automatic expiry. They preserve late open-handle writes but need manual review before cleanup. A source and its sibling deployment directory must support a same-filesystem directory move for copy updates; failures retain recovery information and report failure.

## Local-only isolation

Inventory stores metadata, not file bodies. Explicit import copies an inventoried unmanaged, system or plugin entry into `local-only/content` under the device data root, leaving its original untouched. The managed copy gets a new local identity and keeps the source inventory ID. Read and edit work on this managed copy; editing checks `expectedRevisionId` and preserves the previous directory. Invalid or stale requests never replace current content.

Import, edit and promotion also require an `operationId`. Retries preserve identity and results. Promotion freezes a complete snapshot, creates a new shared identity and queues it through normal shared synchronization. Its immediate response confirms local queuing; server publication and deployment are separate observations.

The online relay accepts at most 6 MiB of base64 file data, 2,000 files, one active request per device and 16 requests overall. Contents exist only for the active HTTP request and in the owning device's local directories. They do not enter the server database, canonical snapshots, shared outbox or another device until explicit promotion. Keep the `local-only` directory out of shared-library backups; backing up an entire device profile is a separate local backup decision.

When an imported original occupies the intended native destination, Codex, Claude Code and Cursor receive a separate `skillhold-{managedSkillId}` folder. The managed copy and original keep their bytes and frontmatter. Import provenance keeps this destination stable across restart and disable/re-enable, even after the original disappears. Other targets with a different destination still use the native frontmatter name. An unrelated entry at either destination is refused rather than adopted.

OpenCode requires the containing directory to match the frontmatter `name`, so it cannot use that alternate folder with unchanged contents. An import from its own destination reports `pending` with `imported_original_name_collision`. Move the original outside all consumed discovery roots, or explicitly edit the managed copy's frontmatter to a new, unused valid name before enabling it there. The original remains untouched. See [OpenCode's name requirements](https://opencode.ai/docs/skills/#validate-names).

An imported original may remain discoverable. Disabling the managed copy then reports `coupled` with `unmanaged_original_remains`, not a claim that the original is disabled. Similarly, compatible discovery paths can expose a Codex or Claude deployment to Cursor or OpenCode. The API lists these consumers and reports `shared_discovery_path` where independent disabling is unavailable.

Native plugin, enterprise and account-synced provider inventories are not enumerated by this filesystem adapter. Personal entries remain unmanaged; known `.system` entries are classified as system-owned. The local inventory API preserves explicit plugin provenance when supplied by discovery. No native plugin registry is rewritten.

## Validation limits

Temporary-home and filesystem tests cover all four target paths, copy and link behavior, custom configuration, conflicts, ownership, restart recovery and content isolation. These tests do not launch authenticated provider sessions. Windows CI validates portable .NET behavior; physical Windows junction privileges, provider reloads and native lifecycle registration require their own platform checks. No running-session reload or physical multi-machine claim follows from a successful filesystem test.
