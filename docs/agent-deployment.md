# Personal discovery and automatic sharing

After pairing, `skillhold-agent run` discovers personal skills and applies shared skills automatically to `HOME/.agents/skills` on every paired computer. Delivery does not depend on finding a coding-agent executable. There are no per-agent enable checkboxes. Signed installers provide OS lifecycle registration; see the [operations runbook](../operations/runbook.md).

Other personal locations remain discovery sources. Skillhold lists their owning computer and location without copying or modifying their files. Explicit read and edit requests use that online computer and its original safe personal location. Sharing is an explicit action and keeps the skill's identity. A skill left local does not enter the canonical library or another computer's cache.

The [discovery matrix](implementation/adapter-capabilities.md) records supported roots and configuration inputs. `applied` confirms files at the shared destination. It does not confirm that a running coding-agent session reloaded them.

## Configuration and discovery

Optional `targets.json` beside `device.json` supplies absolute discovery inputs. For isolated fixtures:

```json
{
	"homeDirectory": "/tmp/skillhold-fixture/home",
	"environmentVariables": {},
	"additionalConsumedRoots": {}
}
```

Without this file, discovery uses the service account's home and supported environment overrides. Linux installations record `HOME`, `PATH` and discovery overrides for service startup and later lifecycle operations, including root-owned companions. `SKILLHOLD_TARGET_HOME` replaces ambient discovery with an isolated fixture home. Restart the companion after changing discovery configuration. The generic `agents` destination cannot be overridden away from that home's `.agents/skills`.

Discovery metadata may retain provider-specific paths and compatibility information. Those fields do not create additional shared deployment destinations. Extra absolute personal roots require separately verified discovery configuration; Skillhold does not recursively search projects.

Codex built-ins are scanned directly under `CODEX_HOME/skills/.system`, using `HOME/.codex` when `CODEX_HOME` is unset. They allow explicit read only. Ordinary folders under `CODEX_HOME/skills` are personal entries. System and known plugin-managed sources cannot be edited, shared or deleted. Filesystem discovery does not enumerate every native plugin, enterprise or account-synced registry.

## Existing folders and local exceptions

Shared delivery compares complete folders, including scripts, references, binary assets, hidden files and executable flags. If an existing same-name folder matches, Skillhold can associate it with the shared identity without rewriting its files. Different contents produce a conflict instead of an automatic overwrite.

A computer's skill menu offers use shared, use local everywhere, and keep local. Collision resolution checks the current shared revision and, when publishing or replacing a local variant, the current local revision. Keep local creates a durable same-name exception. It does not require a duplicate directory or a renamed copy. Exceptions survive restart, reconnect, later shared revisions, stop-sharing and shared deletion until explicitly changed.

Shared installations use owned copies at `.agents/skills`. External edits enter synchronization with their base revision, and competing changes remain conflicts. Journals and retained complete revisions support interrupted operations. Personal saves retain old and proposed snapshots locally, then replace files at their owning location. The companion recovers interrupted saves and deletions from its durable local snapshots and operation metadata on startup or the next inventory access. Intervening edits remain preserved and block ambiguous recovery. Original browser requests can replay the recovered receipt.

## Stop-sharing and deletion

Stop-sharing is separate from delete. The owner explicitly chooses to keep existing copies on all computers or retain a copy on one named paired computer. The server retains that policy so offline computers apply it after reconnecting. Chosen retained installations become independent local folders. Other computers remove only clean owned shared installations. Dirty copies or unsent changes block removal and require attention, including the option to keep local. Existing local exceptions survive either choice. Keep-all does not install new copies on never-synced computers; they report "No existing copy".

A chosen keeper that has never received the skill downloads the retained shared revision when it reconnects. An unequal existing folder remains a conflict until the owner chooses which version to retain. The stopped skill stays reachable from that computer's attention status. Using the shared version there creates an independent local copy and preserves the displaced original; it does not restart sharing.

Explicit personal deletion is version checked and retains the complete folder outside discovery, with a durable operation receipt for retries. System and plugin sources cannot be deleted. A cross-filesystem move into local retention fails safely rather than falling back to destructive erasure. Shared deletion has its own revisioned library operation; it is not another spelling of stop-sharing.

## APIs and privacy

Owner requests use a session cookie and `X-CSRF-Token` for mutations:

- `GET /api/devices/{deviceId}/deployment/` returns discovery metadata, local inventory, automatic desired actions, observations and last report time.
- `POST /api/devices/{deviceId}/deployment/skills/{skillId}/action` requests `keep-local`, `use-shared` or `use-local-everywhere`, guarded by operation and shared/local revision inputs.
- `GET /api/library/skills/{skillId}/sharing` reads sharing state.
- `POST /api/library/skills/{skillId}/stop-sharing` records an operation ID, expected shared revision and `keep-all` or `keep-one` retention choice. `keep-one` names a paired computer.
- `POST /api/devices/{deviceId}/deployment/local-commands` explicitly reads, edits, shares or deletes local content while its owning companion is online. The retired manual import command is rejected.

Device credentials report only their own inventory and observations and fetch their own desired actions and local requests. Desired actions are durable. Observations acknowledge an operation and actual applied revision; a server save is not proof of delivery. The retired per-target selection mutation returns HTTP 410.

`DeploymentChanged` prompts reconciliation. Periodic HTTP reconciliation remains authoritative. Private local relay requests expire after 20 seconds rather than being persisted for a disconnected computer. The relay accepts at most 6 MiB of base64 file data, 2,000 files, one active request per device and 16 requests overall. Private contents stay in the active request and owning computer's local directories until explicit sharing. They do not enter routine inventory, logs, canonical snapshots or shared backups. Keep device-local content and retained revisions out of shared-library backups.

## Upgrade from per-agent deployment

Migration v008 adds sharing-policy metadata while retaining legacy selections and observations. Upgraded companions stop using those per-target selections. Shared installations already under `.agents/skills` transfer their registry identity to the generic destination and reconcile through the existing guarded copy/rename engine. Other legacy owned installations are relinquished in place before shared cache changes. Their links materialize as independent copies; existing copies remain independent. The migration does not destructively remove skills from other personal roots.

An unsafe legacy link parent or failed detachment stops the current reconciliation cycle before cache updates. Repair the path or filesystem access and let the companion retry; it must detach that link before continuing shared synchronization.

Historical manual imports may have separate identities and provenance. Known import aliases with equal complete contents are hidden as duplicate rows while their bytes and metadata remain retained. Historical promotion provenance connects matching originals with their shared record. Differing imported copies and originals remain separate; matching names alone never justify merging them. Upgrade all paired companions together so old clients cannot continue the obsolete selection workflow alongside automatic sharing.

## Validation limits

Temporary-home tests cover discovery, direct personal access, built-in read-only behavior, complete-folder comparisons, ownership, copy/link migration, exceptions, policy replay, stale revisions and recovery. They do not launch authenticated provider sessions. Native Windows lifecycle and link privileges, real multi-machine behavior and provider reloads require separate platform verification. No running-session reload claim follows from successful file application.
