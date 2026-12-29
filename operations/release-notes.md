# Release candidate notes

## Server storage

Use a clean server installation. Previous editable server folders and backup bundles are incompatible. Keep the old installation intact. Manage shared skills in the dashboard or pair the companion for local files, including on the server host. The [backup procedure](runbook.md) now covers SQLite and the entire immutable revision store.

## Supported platforms

Supported package targets are Linux x64 server/client and Windows x64 client. Windows synchronization runs only while the user is signed in. ARM64, Windows server packages, project skills, automatic server self-update and authenticated coding-agent reload verification are outside this release.

Production signing and HTTPS hosting are operator inputs. Real Windows desktop notifications/session recovery, locked-file replacement, Linux systemd/lingering and physical multi-machine acceptance remain rollout gates until demonstrated. Historical server restore requires controlled client re-enrollment with pending edits preserved. See the [runbook](runbook.md) and [release checklist](release-checklist.md).
