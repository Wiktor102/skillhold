# Release candidate notes

## Server storage

Use a clean server installation. Previous editable server folders and backup bundles are incompatible. Keep the old installation intact. Manage shared skills in the dashboard or pair the companion for local files, including on the server host. The [backup procedure](runbook.md) now covers SQLite and the entire immutable revision store.

## Stage 08 candidate

The Stage 08 candidate builds on Skillhold 0.7.0, protocol 1, with the complete shared library, device sync, personal coding-agent deployments, dashboard editing, Windows notification tray, signed installers and recoverable client updates delivered in earlier stages. It is identified by the reviewed Stage 08 commit and is not a published release.

Stage 08 adds portable real-process acceptance, offline server backup/restore with integrity checks and the operations runbook. Confirmed audit findings and their regressions are recorded in the [historical Stage 08 record](https://github.com/Wiktor102/skills-sync/blob/f5e6d7e8cd1097ca667e95b81cb661808fa4346e/docs/implementation/handoffs/08.md). Existing server and local schemas remain compatible unless the handoff explicitly records a change.

Supported package targets are Linux x64 server/client and Windows x64 client. Windows synchronization uses interactive-user logon tasks and does not promise operation while fully logged out. ARM64, Windows server packages, project skills, automatic server self-update and authenticated coding-agent reload verification are outside this release.

Production signing and HTTPS hosting are operator inputs. Real Windows desktop notifications/session recovery, locked-file replacement, Linux systemd/lingering and physical multi-machine acceptance remain rollout gates until demonstrated. Historical server restore requires controlled client re-enrollment with pending edits preserved. See the [runbook](runbook.md) and [release checklist](release-checklist.md).
