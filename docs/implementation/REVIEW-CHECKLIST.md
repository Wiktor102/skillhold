# Acceptance checklist

Use this as a review aid, not a substitute for evidence. Record actual commands, platforms and results in handoffs. Unavailable native checks stay unverified.

## Product

- [ ] Shared complete skill folders have stable IDs and immutable history.
- [ ] Per-device/per-agent selections reflect actual deployment capability.
- [ ] Machine-local personal skills remain private to their device; project skills are excluded.
- [ ] Explicit promotion/import works without destroying original content.
- [ ] Markdown/supporting-file editing, preview, search, history and conflicts work against real APIs.
- [ ] External edits from every supported location are detected, including copied deployments.
- [ ] Server save, client receipt and target deployment are distinct states.
- [ ] All active Windows tray clients receive grouped relevant notifications.
- [ ] Returning Windows tray clients receive a deduplicated catch-up summary and unresolved failures.
- [ ] Hosted fresh install/reinstall/repair/uninstall are tested.
- [ ] Hosted Linux server-install mode and controlled initial setup are tested separately from clients.
- [ ] Dashboard updates selected clients with real process replacement and rollback.

## No data loss

- [ ] Offline concurrent edit, rename-vs-edit and delete-vs-edit preserve all competing content.
- [ ] Retry after lost acknowledgement is idempotent.
- [ ] Watcher loss/overflow and restart reconcile correctly.
- [ ] Own-write handling does not drop external writes.
- [ ] Interrupted DB/filesystem operations recover consistently.
- [ ] Dirty target copies and unsaved editor buffers are never overwritten silently.
- [ ] Unmanaged folders, local-only content and source targets survive disable/uninstall.
- [ ] Tombstones prevent offline resurrection.
- [ ] Backup/restore includes consistent metadata and file snapshots.
- [ ] Updates and rollback preserve queue, credentials and pending edits.

## Boundaries

- [ ] Path traversal, archives, Unicode/case collisions, ADS, reserved names and link escapes rejected.
- [ ] Authoritative target discovery paths and overrides recorded with sources.
- [ ] Shared discovery directories do not create false independent toggles.
- [ ] Login bootstrap, CSRF, pairing replay/expiry, scope and revocation tested.
- [ ] Open connections lose authority after revocation.
- [ ] Device credentials cannot create administrative jobs or impersonate another device.
- [ ] Signed release manifests verified against trusted keys; tampering rejected.
- [ ] Update requests cannot execute arbitrary commands or fetch arbitrary trusted-looking URLs.
- [ ] Local IPC permissions restrict tray/control access.
- [ ] Sync runs as the intended account, Linux root companion scope requires explicit opt-in, and logs contain no secrets/content.

## Platform and design

- [ ] Windows and Linux portable builds and process tests pass.
- [ ] Windows native notifications/task lifecycle tested or explicitly unverified.
- [ ] Linux real systemd/lingering tested or explicitly unverified.
- [ ] Mixed client/server version behavior is defined.
- [ ] CPU/OS support and deployment caveats are honest.
- [ ] Minimal modern dark interface; no title eyebrows or filler copy.
- [ ] Keyboard, contrast, focus, narrow layout, loading/error/offline states inspected.
- [ ] No mock data masquerades as a functioning workflow.
- [ ] Production release signing/hosting/TLS inputs are documented.
- [ ] PR contains only intended changes, handoff is current, no secrets/artifacts accidentally committed.

## Development, native installation and self-hosting

These gates apply to stages 09 through 12. Planning them does not close the
existing native-platform gates above.

- [ ] `pnpm dev` prepares missing supported packages; explicit rebuild and stale-download detection work for successive dirty edits.
- [ ] API/proxy downloads provide complete runnable installers and only available platform artifacts.
- [ ] LAN-address onboarding, download, pairing and actual sync work; localhost and firewall guidance is actionable.
- [ ] Explicit development HTTP/trust remains isolated from production HTTPS/signing and preserves pairing authority.
- [ ] The server-driven `DEV` pill sits above sign-out and stays absent outside Development.
- [ ] Native Windows installation requires no PowerShell prerequisite; package-format evidence, numeric version mapping and development certificate steps are documented.
- [ ] Chosen Windows lifecycle/update mechanisms preserve credentials, pending edits and skill data through install, repair, update/recovery and uninstall.
- [ ] Docker/Compose hosts only API/dashboard; native companions remain separately installed.
- [ ] Non-root deployment, complete persistent storage, controlled bootstrap, health and trusted HTTPS/proxy configuration are demonstrated.
- [ ] Container restart/recreation, upgrade, stopped-server backup and protected historical restore preserve the documented data/authority policy.
- [ ] One release command initiates cross-platform CI; dry runs publish nothing and public assets/images share the authoritative product version.
- [ ] GitHub release downloads/updates retain signature/hash/protocol verification, immutable versions and stable/prerelease separation.
- [ ] Release signing secrets stay external, duplicate publication is refused, and actual publication has explicit authorization.
