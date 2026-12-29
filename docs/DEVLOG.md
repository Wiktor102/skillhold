# Skillhold development log

## December 2026

- Published [0.8.0-rc.4](https://github.com/Wiktor102/skillhold/releases/tag/v0.8.0-rc.4) on December 27. The [release workflow](../operations/releasing.md) builds the Linux and Windows packages, signs the manifest and publishes the server image. The candidate predates the fixes for folders without a `SKILL.md`, reopening the Windows tray and installing the Windows certificate.
- Added [Docker Compose hosting](../operations/docker-hosting.md). On a disposable server we tested backup and restore, then checked login, WebSockets and an 83 MB upload through Caddy and nginx.

## Earlier work

- Built the shared library and dashboard. Owners can pair computers, edit skills, inspect revisions and resolve conflicts. Companions queue offline edits and keep personal skills local until their owner shares them.
- Added signed installers and remote updates. Linux process tests covered rollback and updater replacement. On Windows 11 we checked installation, startup at sign-in, opening conflicts from notifications and manual repair with enrollment and files intact. Those checks predate the current release candidate.
- Added browser checks and two-device tests for editing, sharing, deletion and recovery. See the [development guide](development.md) for the local setup.

Before a stable release, follow the [release checklist](../operations/release-checklist.md).
The [earlier test records](https://github.com/Wiktor102/skillhold/tree/eaca3b9101da854c5723b3b4b6428dd935288d21/docs/implementation) are available in Git history.
